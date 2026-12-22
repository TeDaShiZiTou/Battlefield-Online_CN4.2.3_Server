using System.Diagnostics;
using System.Text.Json;

namespace BfoOffline;

internal static class Program
{
#if PATCHER_SKIN
    private const string LauncherTitle = "GameLauncher";
#else
    private const string LauncherTitle = "BFOL单机启动器";
#endif
    public const string Copyright = "© Copyright 特大狮子头开发 免费使用 不得倒卖";
    public static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "offline", "runtime"))) return Path.Combine(dir.FullName, "offline");
            if (Directory.Exists(Path.Combine(dir.FullName, "runtime")) && Directory.Exists(Path.Combine(dir.FullName, "Data"))) return dir.FullName;
        }
        throw new DirectoryNotFoundException("未找到 offline 运行目录，请把启动器放在游戏主目录。");
    }
    [STAThread]
    internal static int Main(string[] args)
    {
        // Must run before anything touches ProcessStartInfo: a parent that exports
        // both HTTPS_PROXY and https_proxy would otherwise abort every launch.
        ProcessEnvironment.CollapseDuplicateNames();
        bool headless = args.Any(a => a is "--check" or "--self-test" or "--consistency-test" or "--verify-fixtures" or "--ui-test" or "--framework-test" or "--update-bot-names" or "--install-local-wallet" or "--install-shop-ui" or "--shop-audit" or "--wallet-http-test" or "--verify-bots" or "--install-gameplay-fixes" or "--install-ammo-hud" or "--install-spawn-weapon" or "--install-clothing" or "--restore-clothing" or "--install-weapon-enchants" or "--restore-weapon-enchants" or "--install-crash-dump" or "--restore-crash-dump" or "--swap-costume-teams" or "--restore-costume-teams" or "--swap-costume-all" or "--use-army-costume" or "--restore-army-costume" or "--probe-costume" or "--fix-eor-crash" or "--restore-eor-crash" or "--install-eor-guards" or "--restore-eor-guards" or "--eor-guard-test" or "--vulkan-test" or "--perf-test" or "--fullset-test" or "--install-fullset-fix" or "--restore-fullset-fix" or "--install-fullset-equip" or "--restore-fullset-equip" or "--install-shader-fix" or "--restore-shader-fix" or "--install-sm-alphatest" or "--restore-sm-alphatest" or "--install-tank-hud" or "--restore-tank-hud" or "--install-alpha-mask" or "--install-stability" or "--restore-stability" or "--install-fem-voice" or "--restore-fem-voice" or "--install-bot-perf" or "--restore-bot-perf" or "--install-squad-leader" or "--restore-squad-leader" or "--lan-test" or "--native-fragment-test" or "--atomic-write-test" or "--install-large-address-aware" or "--laa-test" or "--install-client-ui-cleanup" or "--restore-client-ui-cleanup");
        string? report = args.Contains("--report") ? args.ElementAtOrDefault(Array.IndexOf(args, "--report") + 1) : null;
        try
        {
            string root = FindRoot();
            if (headless)
            {
                object result;
                if (args.Contains("--atomic-write-test")) result = AtomicWriteTests.Run();
                else if (args.Contains("--laa-test")) result = LargeAddressAwarePatchTests.Run();
                else if (args.Contains("--consistency-test")) result = SelfTests.Consistency(root);
                else if (args.Contains("--shop-audit")) result = SelfTests.ShopAudit(root);
                else if (args.Contains("--install-shop-ui")) result = ShopUiPatch.Install(root);
                else if (args.Contains("--install-ammo-hud")) result = GameplayMaintenance.InstallAmmoHud(root);
                else if (args.Contains("--install-spawn-weapon")) result = GameplayMaintenance.InstallSpawnWeapon(root);
                else if (args.Contains("--install-clothing")) result = GameplayMaintenance.InstallClothing(root, true);
                else if (args.Contains("--restore-clothing")) result = GameplayMaintenance.InstallClothing(root, false);
                else if (args.Contains("--install-weapon-enchants")) result = GameplayMaintenance.InstallWeaponEnchants(root, true);
                else if (args.Contains("--restore-weapon-enchants")) result = GameplayMaintenance.InstallWeaponEnchants(root, false);
                else if (args.Contains("--install-crash-dump")) result = CrashDumpPatch.Install(root, true);
                else if (args.Contains("--restore-crash-dump")) result = CrashDumpPatch.Install(root, false);
                else if (args.Contains("--swap-costume-teams")) result = CostumeTeamPatch.Install(root, true);
                else if (args.Contains("--restore-costume-teams")) result = CostumeTeamPatch.Install(root, false);
                else if (args.Contains("--swap-costume-all")) result = CostumeTeamPatch.Install(root, true, true);
                else if (args.Contains("--use-army-costume")) result = CostumeArmyPatch.Install(root, true);
                else if (args.Contains("--probe-costume")) result = CostumeProbe.Run();
                else if (args.Contains("--restore-army-costume")) result = CostumeArmyPatch.Install(root, false);
                else if (args.Contains("--fix-eor-crash")) result = RoundEndPatch.Install(root, true);
                else if (args.Contains("--restore-eor-crash")) result = RoundEndPatch.Install(root, false);
                else if (args.Contains("--install-eor-guards")) result = EorBoardPatch.Install(root, true);
                else if (args.Contains("--restore-eor-guards")) result = EorBoardPatch.Install(root, false);
                else if (args.Contains("--eor-guard-test")) result = EorBoardPatchTests.Run(root);
                else if (args.Contains("--vulkan-test")) result = VulkanModeTests.Run();
                else if (args.Contains("--perf-test")) result = PerformanceModeTests.Run();
                else if (args.Contains("--fullset-test")) result = FullsetCostumePatchTests.Run(root);
                else if (args.Contains("--install-fullset-fix")) result = FullsetCostumePatch.Install(root, true);
                else if (args.Contains("--restore-fullset-fix")) result = FullsetCostumePatch.Install(root, false);
                else if (args.Contains("--install-fullset-equip")) result = FullsetEquipPatch.Install(root, true);
                else if (args.Contains("--restore-fullset-equip")) result = FullsetEquipPatch.Install(root, false);
                else if (args.Contains("--install-shader-fix")) result = SkinnedMeshShaderPatch.Install(root, true);
                else if (args.Contains("--restore-shader-fix")) result = SkinnedMeshShaderPatch.Install(root, false);
                else if (args.Contains("--install-sm-alphatest")) result = SkinnedMeshAlphaTestPatch.Install(root, true);
                else if (args.Contains("--restore-sm-alphatest")) result = SkinnedMeshAlphaTestPatch.Install(root, false);
                else if (args.Contains("--install-tank-hud")) result = TankHudPatch.Install(root, true);
                else if (args.Contains("--restore-tank-hud")) result = TankHudPatch.Install(root, false);
                else if (args.Contains("--install-alpha-mask")) result = CostumeAlphaMaskPatch.Install(root);
                else if (args.Contains("--install-stability")) result = StabilityPatch.Install(root, true);
                else if (args.Contains("--restore-stability")) result = StabilityPatch.Install(root, false);
                else if (args.Contains("--install-fem-voice")) result = FemaleVoicePatch.Install(root, true);
                else if (args.Contains("--restore-fem-voice")) result = FemaleVoicePatch.Install(root, false);
                else if (args.Contains("--install-bot-perf")) result = BotPerfPatch.Install(root, true);
                else if (args.Contains("--restore-bot-perf")) result = BotPerfPatch.Install(root, false);
                else if (args.Contains("--install-squad-leader")) result = SquadAutoLeaderPatch.Install(root, true);
                else if (args.Contains("--restore-squad-leader")) result = SquadAutoLeaderPatch.Install(root, false);
                else if (args.Contains("--lan-test")) result = LanLobbyTests.Run(root);
                else if (args.Contains("--install-gameplay-fixes")) result = GameplayMaintenance.Install(root);
                else if (args.Contains("--install-large-address-aware")) result = LargeAddressAwarePatch.Install(root);
                else if (args.Contains("--install-client-ui-cleanup")) result = ClientUiCleanupPatch.Install(root, true);
                else if (args.Contains("--restore-client-ui-cleanup")) result = ClientUiCleanupPatch.Install(root, false);
                else if (args.Contains("--native-fragment-test")) result = NativeFragmentTests.Run(root);
                else if (args.Contains("--verify-bots")) result = SelfTests.VerifyBots(root);
                else if (args.Contains("--wallet-http-test")) result = SelfTests.LocalWalletHttp(root);
                else if (args.Contains("--install-local-wallet")) result = LocalWalletPatch.Install(root);
                else if (args.Contains("--update-bot-names")) result = BotNames.Update(root);
                else if (args.Contains("--ui-test"))
                {
                    ApplicationConfiguration.Initialize();
                    string? preview = args.Contains("--preview") ? args.ElementAtOrDefault(Array.IndexOf(args, "--preview") + 1) : null;
#if PATCHER_SKIN
                    result = PatcherSkinTests.Ui(root, preview);
#else
                    result = SelfTests.Ui(root, preview);
#endif
                }
#if NETFRAMEWORK
                else if (args.Contains("--framework-test")) result = FrameworkTests.Run(root);
#endif
                else if (args.Contains("--self-test")) result = SelfTests.Run(root);
                else if (args.Contains("--verify-fixtures")) result = SelfTests.Verify(root, args[Array.IndexOf(args, "--verify-fixtures") + 1]);
                else
                {
                    LaunchPreflight.Validate(root);
                    string clientPath = Path.Combine(root, "runtime", "BFOClient.exe");
                    var options = Features.Load(root); var plans = NativeFeatures.Prepare(root, options); VulkanMode.Validate(root, options.EnableVulkan); var clientMemory = LargeAddressAwarePatch.Prepare(clientPath); var clientUi = ClientUiCleanupPatch.Prepare(clientPath); var eorGuard = EorBoardPatch.Prepare(clientPath); var mainBytes = File.ReadAllBytes(Path.Combine(root, "runtime", "BFO.MainDLL.dll")); var rendBytes = File.ReadAllBytes(Path.Combine(root, "runtime", "BFO.RendDX9.dll")); var smAlphaTestFix = SkinnedMeshAlphaTestPatch.Describe(rendBytes); var fullsetFix = FullsetCostumePatch.Describe(mainBytes); var fullsetEquipFix = FullsetEquipPatch.Describe(File.ReadAllBytes(clientPath)); var shaderFix = SkinnedMeshShaderPatch.Describe(File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "shaders.vfs"))); var alphaMaskFix = CostumeAlphaMaskPatch.Describe(File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "objects", "costumes.vfs"))); var tankHudFix = TankHudPatch.DescribeFile(Path.Combine(root, "runtime", "mods", "bfo", "objects", "vehicles.vfs")); var stabilityFix = StabilityPatch.Describe(mainBytes); var femVoiceFix = FemaleVoicePatch.Describe(mainBytes, File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "common.vfs"))); var squadLeaderFix = SquadAutoLeaderPatch.Describe(mainBytes); var botPerfFix = BotPerfPatch.Describe(File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "settings.vfs")), File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "ai.vfs"))); var inv = new Inventory(root);
                    result = new { success = true, implementation = "C#", external_python_required = false, self_contained = Platform.SelfContained, target_framework = Platform.TargetFramework, root, prerequisites = "passed", options, catalogue_count = inv.Catalogue.Count, package_count = inv.Packages.Count, enchantable_count = inv.EnchantableCount, coupon_count = inv.CouponCount, files = NativeFeatures.Describe(plans), sm_alpha_test_fix = smAlphaTestFix, fullset_costume_fix = fullsetFix, fullset_equip_fix = fullsetEquipFix, skinned_mesh_shader_fix = shaderFix, costume_alpha_mask_fix = alphaMaskFix, tank_hud_fix = tankHudFix, stability_fix = stabilityFix, female_voice_fix = femVoiceFix, squad_auto_leader_fix = squadLeaderFix, bot_perf_fix = botPerfFix, client_memory = LargeAddressAwarePatch.Describe(clientMemory), client_ui_cleanup = ClientUiCleanupPatch.Describe(clientUi), eor_board_guard = EorBoardPatch.Describe(eorGuard), vulkan = VulkanMode.Describe(root, options.EnableVulkan), performance_mode = PerformanceMode.Describe(options.EnablePerformanceMode), game_started = false, service_started = false };
                }
                if (report != null) Atomic.Json(report, result);
                Console.WriteLine(JsonSerializer.Serialize(result)); return result is ConsistencyReport { success: false } ? 1 : 0;
            }
            using var mutex = new Mutex(false, @"Local\BFOOfflineLauncherUI", out bool created);
            ApplicationConfiguration.Initialize();
            if (!created) { MessageBox.Show("启动器已经打开，请切换到现有窗口。", LauncherTitle); return 0; }
#if PATCHER_SKIN
            Application.Run(new PatcherWindow(root, autostart: args.Contains("--autostart"))); return 0;
#else
            Application.Run(new LauncherWindow(root, args.Contains("--autostart"))); return 0;
#endif
        }
        catch (Exception error)
        {
            if (headless)
            {
                var failure = new { success = false, error = error.ToString(), game_started = false, service_started = false };
                if (report != null) Atomic.Json(report, failure);
                Console.Error.WriteLine(JsonSerializer.Serialize(failure));
            }
            else MessageBox.Show(error.Message, LauncherTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

internal sealed class LauncherWindow : Form
{
    private readonly string root;
    private readonly CheckBox vsync = new() { Text = "禁用垂直同步", AutoSize = true };
    private readonly CheckBox mouse = new() { Text = "禁用鼠标平滑（即时 X/Y 输入）", AutoSize = true };
    private readonly CheckBox vulkan = new() { Text = "启用 Vulkan (DXVK)", AutoSize = true };
    private readonly Button lanButton = new() { Name = "LanSettingsButton", Text = "联机设置" };
    private readonly Button start = new() { Name = "StartGameButton", Text = "启动游戏" };
    private readonly Button end = new() { Text = "结束游戏", Enabled = false };
    private readonly Label state = new() { Text = "准备就绪 · 保留上次画面设置", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private Features lanOptions = new();
    private CancellationTokenSource? session;
    private bool closing, loading = true;
    public LauncherWindow(string root, bool autostart)
    {
        this.root = root;
        Text = "BFOL单机启动器 | Battlefield Online Offline Launcher";
        Font = new Font("Microsoft YaHei UI", 9);
        BackColor = Color.White; ForeColor = Color.FromArgb(36, 43, 52);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(680, 264); FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        string icon = Path.Combine(Directory.GetParent(root)!.FullName, "battlefieldonline.ico");
        if (File.Exists(icon)) Icon = new Icon(icon);
        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(14), BackColor = Color.White };
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 28, 40, 28, 34, 36, 44, 26 }) frame.RowStyles.Add(new RowStyle(SizeType.Absolute, height));

        var header = Row(-1);
        header.Controls.Add(new Label { Text = "BATTLEFIELD ONLINE", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(135, 143, 153), Margin = new Padding(0, 0, 0, 6) }, 0, 0);
        frame.Controls.Add(header, 0, 0);

        string gameRoot = Directory.GetParent(root)!.FullName;
        var location = Row(70, -1, 94);
        location.Controls.Add(new Label { Text = "游戏位置", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty }, 0, 0);
        var pathBox = new TextBox { Name = "GameLocation", Text = gameRoot, ReadOnly = true, BackColor = Color.FromArgb(248, 249, 251),
            BorderStyle = BorderStyle.FixedSingle, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 8, 0), TabStop = false };
        location.Controls.Add(pathBox, 1, 0);
        var folder = new Button { Text = "打开目录", Margin = new Padding(0, 5, 0, 5) }; StyleButton(folder);
        folder.Click += (_, _) => Process.Start(new ProcessStartInfo(gameRoot) { UseShellExecute = true });
        location.Controls.Add(folder, 2, 0); frame.Controls.Add(location, 0, 1);

        frame.Controls.Add(new Label { Text = "启动设置", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font(Font, FontStyle.Bold), Margin = Padding.Empty }, 0, 2);
        var switches = Row(-1, -1, -1);
        switches.Controls.Add(vsync, 0, 0); switches.Controls.Add(mouse, 1, 0); switches.Controls.Add(vulkan, 2, 0);
        foreach (var control in new[] { vsync, mouse, vulkan }) { control.Anchor = AnchorStyles.Left; control.Margin = Padding.Empty; control.UseVisualStyleBackColor = false; control.BackColor = Color.White; }
        frame.Controls.Add(switches, 0, 3);
        state.ForeColor = Color.FromArgb(69, 92, 112); state.BackColor = Color.FromArgb(246, 248, 250); state.Padding = new Padding(8, 0, 8, 0); state.Margin = new Padding(0, 4, 0, 4);
        frame.Controls.Add(state, 0, 4);

        var buttons = Row(96, 104, 108, -1, 136);
        var logs = new Button { Text = "查看日志", Margin = new Padding(0, 5, 8, 5) }; StyleButton(logs);
        logs.Click += (_, _) => { string path = Path.Combine(root, "evidence"); Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); };
        end.Margin = new Padding(0, 5, 8, 5); StyleButton(end);
        lanButton.Margin = new Padding(0, 5, 8, 5); StyleButton(lanButton);
        lanButton.Click += (_, _) => OpenLanSettings();
        start.Margin = new Padding(0, 5, 0, 5); StyleButton(start);
        start.BackColor = Color.FromArgb(33, 136, 56); start.ForeColor = Color.White; start.Font = new Font(Font, FontStyle.Bold);
        start.FlatAppearance.BorderSize = 0; start.FlatAppearance.MouseOverBackColor = Color.FromArgb(28, 116, 48); start.FlatAppearance.MouseDownBackColor = Color.FromArgb(22, 95, 39);
        buttons.Controls.Add(logs, 0, 0); buttons.Controls.Add(end, 1, 0); buttons.Controls.Add(lanButton, 2, 0); buttons.Controls.Add(start, 4, 0); frame.Controls.Add(buttons, 0, 5);
        frame.Controls.Add(new Label { Text = Program.Copyright, Dock = DockStyle.Fill, Font = new Font(Font.FontFamily, 8.5f),
            TextAlign = ContentAlignment.BottomLeft, ForeColor = Color.FromArgb(144, 151, 161), Margin = Padding.Empty }, 0, 6);
        Controls.Add(frame);
        var options = Features.Load(root); lanOptions = options; vsync.Checked = options.DisableVsync; mouse.Checked = options.DisableMouseSmoothing; vulkan.Checked = options.EnableVulkan; loading = false;
        RefreshLanLabel();
        vsync.CheckedChanged += (_, _) => Save(); mouse.CheckedChanged += (_, _) => Save(); vulkan.CheckedChanged += (_, _) => Save();
        start.Click += async (_, _) => await StartGame();
        end.Click += (_, _) => { if (MessageBox.Show(this, "结束本次启动的游戏？未完成的对局会中断。", Text, MessageBoxButtons.YesNo) == DialogResult.Yes) Stop(); };
        FormClosing += (_, e) =>
        {
            if (session == null) return;
            e.Cancel = true;
            if (closing || MessageBox.Show(this, "游戏仍在运行。是否结束本次游戏并关闭启动器？", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            closing = true; Stop();
        };
        Shown += async (_, _) => { if (autostart) await StartGame(); };
    }
    private static TableLayoutPanel Row(params int[] widths)
    {
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = widths.Length, RowCount = 1, Margin = Padding.Empty, Padding = Padding.Empty };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (int width in widths) row.ColumnStyles.Add(new ColumnStyle(width < 0 ? SizeType.Percent : SizeType.Absolute, width < 0 ? 100 : width));
        return row;
    }
    private static void StyleButton(Button button)
    {
        button.Dock = DockStyle.Fill; button.AutoSize = false; button.Padding = Padding.Empty; button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false; button.BackColor = Color.FromArgb(242, 244, 247); button.ForeColor = Color.FromArgb(48, 65, 86);
        button.FlatAppearance.BorderColor = Color.FromArgb(213, 219, 228); button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 237, 244); button.FlatAppearance.MouseDownBackColor = Color.FromArgb(221, 228, 237);
        button.Cursor = Cursors.Hand;
    }
    private void RefreshLanLabel() => lanButton.Text = LanNetwork.NormalizeMode(lanOptions.NetworkMode) switch
    {
        LanNetwork.ModeHost => "联机: 房主",
        LanNetwork.ModeJoin => "联机: 加入",
        _ => "单机 / 联机"
    };
    private void OpenLanSettings()
    {
        if (session != null) return;
        using var dialog = new LanSettingsDialog(Selected());
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        lanOptions = lanOptions with
        {
            NetworkMode = dialog.SelectedMode,
            LanHostIp = dialog.SelectedHostIp,
            LanLobbyPort = dialog.SelectedLobbyPort,
            LanGamePort = dialog.SelectedGamePort
        };
        RefreshLanLabel();
        Save();
    }
    private Features Selected() => lanOptions with { DisableVsync = vsync.Checked, DisableMouseSmoothing = mouse.Checked, EnableVulkan = vulkan.Checked };
    private void Save()
    {
        if (loading) return;
        try { Selected().Save(root); state.Text = "选项已保存，下次启动生效；画面设置保持不变。"; }
        catch (Exception e) { MessageBox.Show(this, e.Message, "选项保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
    private void Stop() { end.Enabled = false; state.Text = "正在结束本次游戏和本地服务……"; session?.Cancel(); }
    private async Task StartGame()
    {
        if (session != null) return;
        var options = Selected();
        try { options.Save(root); } catch (Exception e) { MessageBox.Show(this, e.Message, "选项保存失败"); return; }
        start.Enabled = vsync.Enabled = mouse.Enabled = vulkan.Enabled = lanButton.Enabled = false; end.Enabled = true;
        session = new(); var token = session.Token;
        var progress = new Progress<string>(s => state.Text = s);
        try { await Task.Run(() => GameLaunch.Run(root, options, s => ((IProgress<string>)progress).Report(s), token)); }
        catch (OperationCanceledException) { state.Text = "本次游戏及本地服务已结束。"; }
        catch (Exception e)
        {
            Directory.CreateDirectory(Path.Combine(root, "evidence"));
            await Platform.AppendText(Path.Combine(root, "evidence", "launcher-csharp-errors.log"), DateTimeOffset.Now + "\n" + e + "\n");
            string detail = e is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse } ? "4500 端口已被占用，请先关闭旧测试服务。" : e.Message;
            state.Text = "启动失败：" + detail;
            if (!closing) MessageBox.Show(this, detail, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            session.Dispose(); session = null; start.Enabled = vsync.Enabled = mouse.Enabled = vulkan.Enabled = lanButton.Enabled = true; end.Enabled = false;
            if (closing) Close();
        }
    }
}
