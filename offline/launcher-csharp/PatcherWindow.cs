using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace BfoOffline;

// The original updater is never executed. Its losslessly extracted artwork is
// embedded here, while the existing offline C# session owns service lifetime.
internal static class PatcherArt
{
    private static readonly Dictionary<(int, bool), Bitmap> cache = [];
    private static Bitmap? background;
    private static readonly Dictionary<string, Bitmap> named = [];
    public static Bitmap Named(string name)
    {
        if (named.TryGetValue(name, out var image)) return image;
        using var stream = typeof(PatcherArt).Assembly.GetManifestResourceStream($"Patcher.{name}.png")
            ?? throw new InvalidDataException("缺少启动器资源：" + name);
        using var decoded = new Bitmap(stream);
        image = new Bitmap(decoded); named.Add(name, image); return image;
    }
    public static Bitmap OfflineBackground()
    {
        if (background != null) return background;
        using var stream = typeof(PatcherArt).Assembly.GetManifestResourceStream("Patcher.OfflineBackground.png")
            ?? throw new InvalidDataException("缺少单机版背景资源");
        using var decoded = new Bitmap(stream);
        return background = new Bitmap(decoded);
    }
    public static Bitmap Get(int id, bool green = false)
    {
        if (cache.TryGetValue((id, green), out var image)) return image;
        using var stream = typeof(PatcherArt).Assembly.GetManifestResourceStream($"Patcher.{id}.png")
            ?? throw new InvalidDataException($"缺少原版皮肤资源：{id}");
        using var decoded = new Bitmap(stream);
        image = new Bitmap(decoded);
        if (green)
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    var c = image.GetPixel(x, y);
                    // Only tint the red panel, not its gold lettering/metal edge.
                    if (c.R > c.G * 1.35 && c.R > c.B * 1.35)
                        image.SetPixel(x, y, Color.FromArgb(c.A, c.G, c.R, c.B));
                }
        if (id != 252) image.MakeTransparent(Color.Magenta);
        cache.Add((id, green), image);
        return image;
    }
}

internal sealed class PatcherButton : Button
{
    private readonly int normal, hover, pressed, disabled;
    private bool over, down;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Green { get; init; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Bitmap? Artwork { get; set; }
    public PatcherButton(string name, string label, Rectangle bounds, int normal, int hover, int pressed, int disabled)
    {
        this.normal = normal; this.hover = hover; this.pressed = pressed; this.disabled = disabled;
        Name = name; Text = label; AccessibleName = label; Bounds = bounds;
        FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; BackColor = Color.Transparent;
        Cursor = Cursors.Hand; UseVisualStyleBackColor = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.SupportsTransparentBackColor, true);
    }
    protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { over = down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        int id = !Enabled ? disabled : down ? pressed : over ? hover : normal;
        e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.DrawImage(Artwork ?? PatcherArt.Get(id, Green && Enabled), ClientRectangle);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -6, -6));
    }
}

// Fill the original banner viewport by cropping, never by stretching pixels.
internal sealed class CoverPictureBox : PictureBox
{
    // Raise the poster about 13 logical pixels from the previous 0.18 anchor.
    // The two-line caption must keep a 12px right/bottom safety inset.
    internal const float VerticalAnchor = 0.38f;
    internal static readonly RectangleF CaptionBounds = new(865, 335, 930, 385);
    internal const float CaptionInset = 12f;
    internal static RectangleF Crop(Size image, Size viewport)
    {
        if (image.Width <= 0 || image.Height <= 0 || viewport.Width <= 0 || viewport.Height <= 0) return RectangleF.Empty;
        float factor = Math.Max((float)viewport.Width / image.Width, (float)viewport.Height / image.Height);
        float width = viewport.Width / factor, height = viewport.Height / factor;
        return new RectangleF((image.Width - width) / 2f, (image.Height - height) * VerticalAnchor, width, height);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image == null) { base.OnPaint(e); return; }
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var attributes = new ImageAttributes();
        attributes.SetWrapMode(WrapMode.TileFlipXY);
        RectangleF source = Crop(Image.Size, ClientSize);
        e.Graphics.DrawImage(Image, ClientRectangle, source.X, source.Y, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
    }
}

internal sealed class PatcherWindow : Form
{
    public const string Credit = "特大狮子头制作 免费使用 禁止倒卖";
    internal static readonly Rectangle WebArea = new(55, 215, 672, 253);
    private readonly string root;
    private readonly Func<string, Features, Action<string>, CancellationToken, Task<int>> runner;
    private readonly Func<string, CancellationToken, Task<int>> videoRunner;
    private readonly CheckBox vsync = new() { Name = "DisableVsync", Text = "禁用垂直同步", AutoSize = false };
    private readonly CheckBox mouse = new() { Name = "DisableMouseSmoothing", Text = "禁用鼠标平滑", AutoSize = false };
    private string statusText = "准备就绪";
    private readonly PatcherButton start, check, settings;
    private readonly ToolTip tips = new();
    private readonly ContextMenuStrip menu = new();
    private readonly ToolStripMenuItem stopMenu;
    private CancellationTokenSource? session;
    private CancellationTokenSource? videoSession;
    private bool closing, checking, loading = true;
    internal bool SessionActive => session != null;
    internal bool VideoActive => videoSession != null;
    internal CheckBox Vsync => vsync;
    internal CheckBox MouseSmoothing => mouse;
    internal PatcherButton StartButton => start;
    internal string StatusText => statusText;

    public PatcherWindow(string root,
        Func<string, Features, Action<string>, CancellationToken, Task<int>>? runner = null,
        Func<string, CancellationToken, Task<int>>? videoRunner = null,
        bool autostart = false)
    {
        this.root = root; this.runner = runner ?? GameLaunch.Run;
        this.videoRunner = videoRunner ?? PatcherVideoOptions.Run;
        SuspendLayout();
        Text = "GameLauncher | Battlefield Online";
        Font = new Font("Microsoft YaHei UI", 9f);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None; MaximizeBox = false;
        ClientSize = new Size(782, 632); StartPosition = FormStartPosition.CenterScreen;
        BackColor = TransparencyKey = Color.Magenta;
        BackgroundImage = PatcherArt.OfflineBackground(); BackgroundImageLayout = ImageLayout.Stretch;
        DoubleBuffered = true;
        var icon = typeof(PatcherWindow).Assembly.GetManifestResourceStream("Patcher.icon.ico");
        if (icon != null) { using (icon) Icon = new Icon(icon); }

        // Equal X/Y scale, vertical crop, and slightly lowered composition.
        // The user's replacement artwork is embedded verbatim at full resolution.
        var panel = new CoverPictureBox { Name = "PromoBanner", Bounds = WebArea,
            BackColor = Color.FromArgb(19, 21, 19), Image = PatcherArt.Named("PromoBanner"),
            SizeMode = PictureBoxSizeMode.Zoom, TabStop = false,
            AccessibleName = "战地风云 Online 宣传图：" + Credit };
        Controls.Add(panel);
        vsync.Bounds = new Rectangle(198, 493, 174, 32);
        mouse.Bounds = new Rectangle(386, 493, 174, 32);
        foreach (var box in new[] { vsync, mouse })
        {
            box.ForeColor = Color.FromArgb(230, 230, 217); box.BackColor = Color.Transparent;
            box.Font = new Font(Font.FontFamily, 10f); box.Cursor = Cursors.Hand;
            box.UseVisualStyleBackColor = false; Controls.Add(box);
        }

        // Coordinates follow the 782x632 original skin, not a new launcher layout.
        var close = AddButton("CloseButton", "关闭", new(760, 162, 22, 21), 175, 176, 177, 175);
        close.Click += (_, _) => Close();
        var minimize = AddButton("MinimizeButton", "最小化", new(738, 162, 22, 21), 187, 188, 189, 187);
        minimize.Click += (_, _) => WindowState = FormWindowState.Minimized;
        var region = AddButton("OfflineModeButton", "单机版", new(48, 480, 131, 77), 267, 267, 267, 267);
        region.Artwork = PatcherArt.Named("OfflineModeButton");
        region.Enabled = false;
        start = AddButton("StartGameButton", "启动游戏", new(572, 480, 163, 77), 193, 194, 195, 260, true);
        start.BackColor = Color.Transparent;
        start.Click += async (_, _) => await StartGame();
        settings = AddButton("VideoOptionsButton", "画面设置", new(572, 557, 81, 24), 196, 197, 198, 196);
        settings.Click += async (_, _) => await OpenVideoOptions();
        check = AddButton("CheckFilesButton", "完整性检查", new(653, 557, 81, 24), 164, 199, 200, 164);
        check.Click += async (_, _) => await CheckFiles();
        LabelAt("LocalVersion", "当前版本：4.2.3", new(219, 185, 340, 20), Color.Gainsboro);

        menu.Items.Add("打开游戏目录", null, (_, _) => OpenFolder(Directory.GetParent(root)!.FullName));
        menu.Items.Add("查看日志", null, (_, _) => OpenFolder(Path.Combine(root, "evidence")));
        stopMenu = new ToolStripMenuItem("结束本次游戏", null, (_, _) => ConfirmStop()) { Enabled = false };
        menu.Items.Add(stopMenu); menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出启动器", null, (_, _) => Close());
        ContextMenuStrip = menu;
        tips.SetToolTip(start, "启动本地服务和游戏；保留上次画面设置。");
        tips.SetToolTip(settings, "打开原版画面设置；点击“好”保存，取消不修改。游戏运行时不可更改。");
        tips.SetToolTip(check, "只读检查单机运行文件和两个开关补丁，不下载、不覆盖文件。");
        tips.SetToolTip(vsync, "禁用实际 D3D9 垂直同步，下次启动生效。");
        tips.SetToolTip(mouse, "禁用实际鼠标平滑，下次启动生效。");
        var options = Features.Load(root); vsync.Checked = options.DisableVsync; mouse.Checked = options.DisableMouseSmoothing;
        loading = false;
        vsync.CheckedChanged += (_, _) => Save(); mouse.CheckedChanged += (_, _) => Save();
        FormClosing += OnClosing;
        close.BringToFront(); minimize.BringToFront();
        ResumeLayout(false);
        // --autostart lets a scripted or shortcut launch reach the same code path
        // as the 启动游戏 button; the window still appears and stays interactive.
        if (autostart) Shown += async (_, _) => await StartGame();
    }
    private void AddArt(int id, Rectangle bounds) => Controls.Add(new PictureBox {
        Name = $"OriginalArt{id}", Image = PatcherArt.Get(id), SizeMode = PictureBoxSizeMode.StretchImage,
        Bounds = bounds, BackColor = Color.Transparent, TabStop = false });
    private PatcherButton AddButton(string name, string text, Rectangle bounds, int n, int h, int p, int d, bool green = false)
    {
        var button = new PatcherButton(name, text, bounds, n, h, p, d) { Green = green };
        Controls.Add(button); return button;
    }
    private Label LabelAt(string name, string text, Rectangle bounds, Color color)
    {
        var label = new Label { Name = name, Text = text, Bounds = bounds, AutoSize = false, AutoEllipsis = true,
            BackColor = Color.Transparent, ForeColor = color, Font = new Font("SimSun", 9f),
            TextAlign = ContentAlignment.MiddleLeft };
        Controls.Add(label); return label;
    }
    private Features Selected() => new() { DisableVsync = vsync.Checked, DisableMouseSmoothing = mouse.Checked };
    private void Save()
    {
        if (loading) return;
        try { Selected().Save(root); statusText = "选项已保存"; }
        catch (Exception error)
        {
            statusText = "保存失败：" + error.Message;
            MessageBox.Show(this, error.Message, "选项保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
    private void OpenFolder(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "无法打开目录"); }
    }
    private void ConfirmStop()
    {
        if (session == null) return;
        if (MessageBox.Show(this, "结束本次游戏？未完成的对局会中断。", Text, MessageBoxButtons.YesNo) == DialogResult.Yes) StopSession();
    }
    internal void StopSession() { statusText = "正在结束本次游戏……"; stopMenu.Enabled = false; session?.Cancel(); }
    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (videoSession != null)
        {
            e.Cancel = true; closing = true; videoSession.Cancel(); return;
        }
        if (session == null) return;
        e.Cancel = true;
        if (closing || MessageBox.Show(this, "游戏仍在运行，是否结束本次游戏并关闭启动器？", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        closing = true; StopSession();
    }
    internal async Task StartGame()
    {
        if (session != null || videoSession != null || checking) return;
        var options = Selected();
        try { options.Save(root); }
        catch (Exception e) { MessageBox.Show(this, e.Message, "选项保存失败"); return; }
        session = new CancellationTokenSource();
        var active = session;
        UpdateEnabled(); stopMenu.Enabled = true;
        var progress = new Progress<string>(text => { if (!IsDisposed) statusText = text; });
        try { await Task.Run(() => runner(root, options, s => ((IProgress<string>)progress).Report(s), active.Token)); }
        catch (OperationCanceledException) when (active.IsCancellationRequested) { statusText = "本次游戏及本地服务已结束"; }
        catch (Exception e)
        {
            statusText = "启动失败：" + e.Message;
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "evidence"));
                await Platform.AppendText(Path.Combine(root, "evidence", "launcher-csharp-errors.log"), DateTimeOffset.Now + "\n" + e + "\n");
            }
            catch (IOException) { /* Do not hide the primary launch error with a log error. */ }
            if (!closing) MessageBox.Show(this, e.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            active.Dispose(); session = null;
            UpdateEnabled(); stopMenu.Enabled = false;
            if (closing) Close();
        }
    }
    private async Task CheckFiles()
    {
        if (session != null || videoSession != null || checking) return;
        checking = true; UpdateEnabled(); statusText = "正在只读检查文件……";
        try
        {
            var selected = Selected();
            await Task.Run(() => {
                LaunchPreflight.Validate(root);
                NativeFeatures.Prepare(root, selected);
                string clientPath = Path.Combine(root, "runtime", "BFOClient.exe");
                LargeAddressAwarePatch.Prepare(clientPath);
                ClientUiCleanupPatch.Prepare(clientPath);
            });
            statusText = "运行文件和开关补丁检查通过";
        }
        catch (Exception e) { statusText = "检查失败：" + e.Message; MessageBox.Show(this, e.Message, "文件检查失败"); }
        finally { checking = false; UpdateEnabled(); }
    }
    private void UpdateEnabled() => start.Enabled = check.Enabled = settings.Enabled = vsync.Enabled = mouse.Enabled
        = session == null && videoSession == null && !checking;

    internal async Task OpenVideoOptions()
    {
        if (session != null || videoSession != null || checking) return;
        videoSession = new CancellationTokenSource();
        var active = videoSession;
        UpdateEnabled(); statusText = "正在打开画面设置……";
        try
        {
            int result = await videoRunner(root, active.Token);
            if (result != 0 && !closing) throw new IOException($"画面设置退出异常：{result}");
            statusText = "画面设置已关闭";
        }
        catch (OperationCanceledException) when (active.IsCancellationRequested) { }
        catch (Exception e)
        {
            statusText = "画面设置失败：" + e.Message;
            if (!closing) MessageBox.Show(this, e.Message, "画面设置", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            active.Dispose(); videoSession = null; UpdateEnabled();
            if (closing) Close();
        }
    }
    // Drag the original artwork and frame without adding a standard title bar.
    protected override void WndProc(ref Message m)
    {
        const int WmNcHitTest = 0x84, HtClient = 1, HtCaption = 2;
        base.WndProc(ref m);
        if (m.Msg == WmNcHitTest && m.Result == new IntPtr(HtClient)) m.Result = new IntPtr(HtCaption);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { tips.Dispose(); menu.Dispose(); }
        base.Dispose(disposing);
    }
}

internal static class PatcherSkinTests
{
    public static object Ui(string root, string? preview)
    {
        var tests = new List<string>();
        void Require(bool yes, string name) { if (!yes) throw new InvalidDataException("TEST FAILED: " + name); tests.Add(name); }
        IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(All(child)));
        using var form = new PatcherWindow(root);
        _ = form.Handle;
        var controls = All(form).ToArray();
        foreach (var c in controls) _ = c.Handle;
        form.PerformLayout();
        float scale = form.DeviceDpi / 96f;
        Require(Math.Abs(form.ClientSize.Width - 782 * scale) < 2 && Math.Abs(form.ClientSize.Height - 632 * scale) < 2, "original 782x632 layout and DPI");
        Require(form.FormBorderStyle == FormBorderStyle.None && form.TransparencyKey == Color.Magenta, "original shaped border");
        Require(!controls.Any(c => c is WebBrowser), "no browser or website host");
        Require(!controls.Any(c => new[] { "OriginalArt286", "OriginalArt178", "OriginalArt181", "OriginalArt172", "OriginalArt262", "OriginalArt169", "OriginalArt184", "OriginalArt281" }.Contains(c.Name)), "website navigation and Razer removed");
        Require(!controls.Any(c => c is ProgressBar || c.Name is "FileProgress" or "TotalProgress"), "no download or update progress controls or percentages");
        foreach (var (name, x) in new[] { ("MinimizeButton", 738), ("CloseButton", 760) })
        {
            var caption = controls.Single(c => c.Name == name);
            Require(Math.Abs(caption.Left - x * scale) < 2 && Math.Abs(caption.Top - 162 * scale) < 2, "original caption location: " + name);
            var interior = Rectangle.Inflate(caption.Bounds, -1, -1);
            Require(!form.Controls.Cast<Control>().Any(c => c != caption && c.Bounds.IntersectsWith(interior)), "unobstructed caption rectangle: " + name);
            Require(form.GetChildAtPoint(new Point(caption.Left + caption.Width / 2, caption.Top + caption.Height / 2)) == caption, "caption hit target: " + name);
        }
        var clean = PatcherArt.OfflineBackground();
        var source = PatcherArt.Get(252);
        var cleanedAreas = new[] { new Rectangle(180, 480, 382, 102), new Rectangle(54, 557, 114, 24), new Rectangle(40, 603, 84, 28) };
        int changed = 0;
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
            {
                bool different = clean.GetPixel(x, y).ToArgb() != source.GetPixel(x, y).ToArgb();
                if (cleanedAreas.Any(area => area.Contains(x, y))) { if (different) changed++; }
                else if (different) throw new InvalidDataException($"Unexpected background change at {x},{y}");
            }
        Require(changed > 20000 && ReferenceEquals(form.BackgroundImage, clean), "obsolete lower status/region/update artwork removed; all other artwork unchanged");
        Require(!controls.Any(c => c.Name is "LaunchMode" or "RegionName" or "LaunchStatus" or "OriginalArt280" or "RegionButton"), "obsolete lower labels and update-after-start removed");
        var modeButton = (PatcherButton)controls.Single(c => c.Name == "OfflineModeButton");
        Require(modeButton.Text == "单机版" && modeButton.Artwork != null && !modeButton.Enabled, "offline-mode badge has real relabelled artwork, not an obsolete region selector");
        Require(controls.Single(c => c.Name == "LocalVersion").Text == "当前版本：4.2.3", "version label contains only the client version; offline-mode badge retained separately");
        var switchesArea = new Rectangle((int)(180 * scale), (int)(480 * scale), (int)(382 * scale), (int)(102 * scale));
        Require(controls.OfType<CheckBox>().All(c => c.Parent == form && switchesArea.Contains(c.Bounds)), "both real switches moved outside banner into former status area");
        Require(!form.Vsync.Bounds.IntersectsWith(form.MouseSmoothing.Bounds), "lower switches do not overlap");
        Require(!controls.Any(c => c.Name is "OfflineCredit" or "OfflinePanel"), "old banner placeholder removed");
        var banner = (PictureBox)controls.Single(c => c.Name == "PromoBanner");
        Require(ReferenceEquals(banner.Image, PatcherArt.Named("PromoBanner")) && banner.Image.Width > 900 && banner.Image.Height > 400,
            "user-provided full-resolution promo artwork embedded in launcher");
        Require(banner is CoverPictureBox && banner.Controls.Count == 0,
            "promo artwork uses equal-scale cover rendering, not stretching or letterboxing");
        RectangleF crop = CoverPictureBox.Crop(banner.Image.Size, banner.ClientSize);
        Require(Math.Abs(crop.Width - banner.Image.Width) < 0.1 && crop.Y > 0
            && Math.Abs(crop.Y - (banner.Image.Height - crop.Height) * CoverPictureBox.VerticalAnchor) < 0.1
            && crop.Y < (banner.Image.Height - crop.Height) / 2f
            && Math.Abs(banner.ClientSize.Width / crop.Width - banner.ClientSize.Height / crop.Height) < 0.0001,
            "banner crops vertically, shifts artwork down, and fills both sides without distortion");
        Require(banner.Image.Size == new Size(1828, 860), "caption safety bounds match the imported artwork dimensions");
        foreach (float dpiScale in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            var viewport = new Size((int)Math.Round(672 * dpiScale), (int)Math.Round(253 * dpiScale));
            RectangleF sourceCrop = CoverPictureBox.Crop(banner.Image.Size, viewport);
            RectangleF text = CoverPictureBox.CaptionBounds;
            float factor = viewport.Width / sourceCrop.Width;
            float rightInset = (sourceCrop.Right - text.Right) * factor / dpiScale;
            float bottomInset = (sourceCrop.Bottom - text.Bottom) * factor / dpiScale;
            Require(sourceCrop.Contains(text) && rightInset >= CoverPictureBox.CaptionInset && bottomInset >= CoverPictureBox.CaptionInset,
                $"both caption lines fully visible with 12px right/bottom safety inset at {dpiScale * 100}% DPI");
        }
        Require(!controls.Any(c => c.Name == "LauncherVersion"), "lower-right offline-version label removed");
        Require(Math.Abs(banner.Left - 55 * scale) < 2 && Math.Abs(banner.Top - 215 * scale) < 2
            && Math.Abs(banner.Width - 672 * scale) < 2 && Math.Abs(banner.Height - 253 * scale) < 2,
            "promo artwork confined to original middle area");
        Require(!banner.Bounds.IntersectsWith(form.Vsync.Bounds) && !banner.Bounds.IntersectsWith(form.MouseSmoothing.Bounds),
            "lower launch options never cover promo artwork");
        Require(controls.OfType<CheckBox>().Select(c => c.Text).Order().SequenceEqual(new[] { "禁用垂直同步", "禁用鼠标平滑" }.Order()), "two real switches");
        Require(form.StartButton.Text == "启动游戏" && form.StartButton.Green, "green offline start button");
        Require(!form.SessionActive && !form.Visible, "constructing window never starts game or listener");
        foreach (var c in controls.Where(c => c is Button or CheckBox))
            Require(c.Parent!.ClientRectangle.Contains(c.Bounds), "control bounds: " + c.Name);
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        if (preview != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(preview))!);
            bitmap.Save(preview, ImageFormat.Png);
        }
        if (Math.Abs(scale - 1f) < 0.001)
        {
            // Compare captured opaque pixels. Win32 PrintWindow emits zero-alpha
            // sentinels at RGB(13,11,12) on this colour-keyed form.
            var original = PatcherArt.Get(252);
            foreach (var area in new[] { new Rectangle(0, 0, 782, 150), new Rectangle(4, 240, 20, 290), new Rectangle(757, 240, 20, 290), new Rectangle(126, 605, 594, 25) })
            {
                int opaqueCompared = 0, alphaSentinels = 0;
                for (int y = area.Top; y < area.Bottom; y++)
                    for (int x = area.Left; x < area.Right; x++)
                    {
                        if (original.GetPixel(x, y).ToArgb() == Color.Magenta.ToArgb()) continue;
                        if (bitmap.GetPixel(x, y).A == 0 && original.GetPixel(x, y).ToArgb() == Color.FromArgb(13, 11, 12).ToArgb())
                        { alphaSentinels++; continue; }
                        opaqueCompared++;
                        if (bitmap.GetPixel(x, y).ToArgb() != original.GetPixel(x, y).ToArgb())
                            throw new InvalidDataException($"Artwork pixel mismatch at {x},{y}: {bitmap.GetPixel(x, y)} vs {original.GetPixel(x, y)}");
                    }
                Require(opaqueCompared > 0, $"original captured artwork: {area}; opaque={opaqueCompared}; PrintWindow alpha sentinel={alphaSentinels}");
            }
        }
        if (preview != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(preview))!);
            bitmap.MakeTransparent(Color.Magenta); bitmap.Save(preview, ImageFormat.Png);
        }
        string temp = Path.Combine(Path.GetTempPath(), "bfo-patcher-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            string helper = PatcherVideoOptions.EnsureExtracted(temp);
            string helperHash = Platform.ToHex(Platform.Sha256(File.ReadAllBytes(helper))).ToLowerInvariant();
            Require(helperHash == PatcherVideoOptions.Sha256, "embedded original settings helper extracted and SHA256 verified");
            var writeTime = File.GetLastWriteTimeUtc(helper);
            Require(PatcherVideoOptions.EnsureExtracted(temp) == helper && File.GetLastWriteTimeUtc(helper) == writeTime, "valid settings helper reused without rewriting");
            File.WriteAllText(helper, "stale helper test");
            PatcherVideoOptions.EnsureExtracted(temp);
            Require(Platform.ToHex(Platform.Sha256(File.ReadAllBytes(helper))).ToLowerInvariant() == helperHash, "stale helper replaced from embedded resource");
            var psi = PatcherVideoOptions.StartInfo(helper);
            Require(psi.WorkingDirectory == Path.Combine(temp, "runtime") && !psi.UseShellExecute && psi.EnvironmentVariables["__COMPAT_LAYER"] == "RunAsInvoker", "native settings runtime directory and no elevation");
            string video = Path.Combine(temp, "video.con"); File.WriteAllText(video, "keep-2560x1440-ultra");
            int calls = 0; Features? received = null;
            using var harness = new PatcherWindow(temp, async (r, options, state, stop) => {
                Interlocked.Increment(ref calls); received = options;
                state("mock-session-ready"); await Task.Delay(Timeout.Infinite, stop); return 0;
            });
            _ = harness.Handle;
            foreach (var c in All(harness)) _ = c.Handle;
            foreach (bool v in new[] { true, false })
                foreach (bool m in new[] { true, false })
                {
                    harness.Vsync.Checked = v; harness.MouseSmoothing.Checked = m;
                    Require(Features.Load(temp) is var f && f.DisableVsync == v && f.DisableMouseSmoothing == m, $"persist options {v}/{m}");
                }
            harness.Vsync.Checked = true; harness.MouseSmoothing.Checked = true;
            Task launch = harness.StartGame();
            void Pump(Func<bool> ready)
            {
                var timer = Stopwatch.StartNew();
                while (!ready() && timer.Elapsed < TimeSpan.FromSeconds(10)) { Application.DoEvents(); Thread.Sleep(5); }
                if (!ready()) throw new TimeoutException("UI mock-session test timed out");
            }
            Pump(() => Volatile.Read(ref calls) == 1 && harness.StatusText == "mock-session-ready");
            Require(received is { DisableVsync: true, DisableMouseSmoothing: true }, "switches passed to shared launch runner");
            Require(harness.SessionActive && !harness.StartButton.Enabled && !harness.Vsync.Enabled, "one active session and disabled options");
            Require(!All(harness).Single(c => c.Name == "VideoOptionsButton").Enabled, "video settings disabled while game is active");
            harness.OpenVideoOptions().GetAwaiter().GetResult();
            Require(!harness.VideoActive, "video settings cannot open during game");
            harness.StartGame().GetAwaiter().GetResult(); Require(calls == 1, "duplicate launch ignored");
            harness.StopSession(); Pump(() => launch.IsCompleted); launch.GetAwaiter().GetResult();
            Require(!harness.SessionActive && harness.StartButton.Enabled && harness.Vsync.Enabled, "cancel cleanup and UI re-enabled");
            using var normalExit = new PatcherWindow(temp, (_, _, state, _) => { state("mock-exit-0"); return Task.FromResult(0); });
            _ = normalExit.Handle;
            Task finished = normalExit.StartGame(); Pump(() => finished.IsCompleted); finished.GetAwaiter().GetResult();
            Require(!normalExit.SessionActive && normalExit.StartButton.Enabled, "normal exit cleanup and UI re-enabled");
            int videoCalls = 0, forbiddenGameCalls = 0;
            using var settingsHarness = new PatcherWindow(temp,
                (_, _, _, _) => { forbiddenGameCalls++; return Task.FromResult(0); },
                async (_, stop) => { videoCalls++; await Task.Delay(Timeout.Infinite, stop); return 0; });
            _ = settingsHarness.Handle;
            Task videoTask = settingsHarness.OpenVideoOptions();
            Require(settingsHarness.VideoActive && !settingsHarness.StartButton.Enabled && !settingsHarness.Vsync.Enabled, "native settings session blocks game and launch options");
            settingsHarness.OpenVideoOptions().GetAwaiter().GetResult();
            settingsHarness.StartGame().GetAwaiter().GetResult();
            Require(videoCalls == 1 && forbiddenGameCalls == 0, "one settings dialog only and no concurrent game launch");
            settingsHarness.Close(); Pump(() => videoTask.IsCompleted); videoTask.GetAwaiter().GetResult();
            Require(!settingsHarness.VideoActive && settingsHarness.IsDisposed, "launcher close cancels and awaits owned settings helper");
            using var settingsExit = new PatcherWindow(temp, videoRunner: (_, _) => Task.FromResult(0));
            _ = settingsExit.Handle;
            settingsExit.OpenVideoOptions().GetAwaiter().GetResult();
            Require(!settingsExit.VideoActive && settingsExit.StartButton.Enabled && All(settingsExit).Single(c => c.Name == "VideoOptionsButton").Enabled,
                "normal settings close restores launcher controls");
            Require(File.ReadAllText(video) == "keep-2560x1440-ultra", "no graphics reset");
        }
        finally { Directory.Delete(temp, true); }
        return new { success = true, implementation = "C# original Patcher artwork", preview, dpi = form.DeviceDpi,
            tests, game_started = false, service_started = false, window_shown = false, mock_session_only = true };
    }
}
