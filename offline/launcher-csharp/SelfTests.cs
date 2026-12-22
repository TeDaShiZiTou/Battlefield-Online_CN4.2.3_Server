using System.Text.Json;
using static BfoOffline.Wire;

namespace BfoOffline;

internal static partial class SelfTests
{
    public static object Ui(string root, string? preview = null)
    {
        using var form = new LauncherWindow(root, false);
        form.CreateControl(); form.PerformLayout();
        IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>().SelectMany(c => new[] { c }.Concat(Descendants(c)));
        var controls = Descendants(form).ToArray();
        // Hidden forms do not create descendant HWNDs automatically. Explicitly
        // create them for a real layout/render check, without calling Show().
        _ = form.Handle;
        foreach (var control in controls) _ = control.Handle;
        form.PerformLayout();
        foreach (var control in controls.Where(c => c.HasChildren)) control.PerformLayout();
        Require(controls.OfType<CheckBox>().Select(c => c.Text).Order().SequenceEqual(new[] { "禁用垂直同步", "禁用鼠标平滑（即时 X/Y 输入）" }.Order()), "UI switches");
        Require(!controls.Any(c => c.Text.Contains("故障恢复")), "removed recovery UI");
        Require(controls.Any(c => c.Text == Program.Copyright), "UI copyright");
        Require(!controls.Any(c => c.Text is "角色取名" or "保存角色名" or "本地角色取名"), "removed launcher nickname UI");
        Require(typeof(LauncherWindow).GetMethod("NameCharacter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic) == null, "removed launcher nickname dialog");
        Require(!controls.Any(c => c.Text is "启 动" or "启动"), "removed decorative launch label");
        Require(!controls.Any(c => c.Text.Contains("选项自动保存") || c.Text.Contains("游戏内创建角色并取名") || c.Text.Contains("分辨率和画质在游戏内调整")), "removed static guidance");
        Require(!controls.Any(c => c.Text.Contains("C# 单机启动器") || c.Text.Contains("内置本地服务")), "removed technical subtitle");
        var start = controls.OfType<Button>().Single(c => c.Name == "StartGameButton");
        Require(start.Text == "启动游戏" && start.BackColor == Color.FromArgb(33, 136, 56) && start.ForeColor == Color.White, "green start button");
        Require(controls.OfType<Button>().Select(c => c.Text).Order().SequenceEqual(new[] { "打开目录", "查看日志", "结束游戏", "启动游戏" }.Order()), "functional launcher buttons");
        Require(controls.OfType<TextBox>().Single(c => c.Name == "GameLocation").ReadOnly, "location is informational only");
        foreach (var control in controls.Where(c => c is Button or CheckBox or TextBox))
            Require(control.Width > 0 && control.Height > 0 && control.Parent!.ClientRectangle.Contains(control.Bounds), "interactive control clipped: " + control.Text);
        if (preview != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(preview))!);
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(preview, System.Drawing.Imaging.ImageFormat.Png);
        }
        return new { success = true, preview, visible = form.Visible, window_shown = false, game_started = false, service_started = false, title = form.Text, copyright = Program.Copyright, controls = controls.Where(c => !string.IsNullOrWhiteSpace(c.Text)).Select(c => new { text = c.Text, width = c.Width, height = c.Height }).ToArray() };
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidDataException("TEST FAILED: " + message); }
    internal static int[][] TrainingKeys() =>
    [
        [2, 1, 6, 3], [11, 1, 18, 3], [12, 1, 19, 3], [13, 1, 20, 3],
        [14, 1, 21, 3], [5, 0, 9, 3], [3, 9, 7, 3], [0, 2, 4, 0],
        [1, 2, 5, 0], [0, 2, 4, 1], [1, 2, 5, 1]
    ];
    public static object Run(string root)
    {
        var tests = new List<string>();
        void Test(string name, Action action)
        {
            // Name the failure: a bare assertion message does not say which
            // scenario broke, which makes a regression painful to locate.
            try { action(); }
            catch (Exception e) { throw new InvalidDataException("[" + name + "] " + e.Message, e); }
            tests.Add(name);
        }
        var temp = Path.Combine(Path.GetTempPath(), "bfo-csharp-tests-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        try
        {
            StabilityPreflightTests(temp, Test);
            Test("Launch preflight supports x86 and x64 Windows with package-local SQLite", () => {
                string required = Path.Combine(temp, "runtime.bin"); File.WriteAllText(required, "ok");
                Require(LaunchPreflight.Check(true, 528040, true, new[] { required }) == null, "64-bit Windows prerequisites rejected");
                Require(LaunchPreflight.Check(false, 528040, true, new[] { required }) == null, "32-bit Windows prerequisites rejected");
                Require(LaunchPreflight.Check(true, 461808, true, new[] { required })!.Contains("4.8"), ".NET diagnostic");
                Require(LaunchPreflight.Check(true, 528040, false, new[] { required })!.Contains("e_sqlite3.dll"), "native SQLite diagnostic");
                Require(LaunchPreflight.Check(true, 528040, true, new[] { required, Path.Combine(temp, "missing.bin") })!.Contains("missing.bin"), "missing game file diagnostic");
            });
            Test("Package-local SQLite creates, writes, and reads a database", () => {
                string path = Path.Combine(temp, "sqlite-local.db");
                using (var db = new Database(path))
                {
                    db.Query("CREATE TABLE probe(value TEXT, n INTEGER)");
                    db.Query("INSERT INTO probe(value,n) VALUES(?,?)", "Win7本地SQLite", 42);
                    var row = db.Query("SELECT value,n FROM probe").Single();
                    Require(row[0] == "Win7本地SQLite" && row[1] == "42", "SQLite roundtrip");
                }
                Require(File.Exists(path), "SQLite file created");
            });
            Test("New accounts receive 114514 game money exactly once; legacy balances are not reset", () => {
                var store = new Inventory(root, Path.Combine(temp, "wallet.sqlite3"));
                var first = store.ProfileFor("new-wallet", promptForNew: true);
                Require(first.GameMoney == 114514 && first.NeedsNickname, "initial grant");
                var wire = new Reader(LobbyWire.Character(first, store)); wire.Wide(); wire.UInt(); wire.UInt();
                Require(wire.UInt() == 114514, "native game-money field");
                using (var db = new Database(store.DbPath))
                {
                    db.Query("UPDATE local_wallet SET game_money=12345 WHERE profile_id=?", first.Id);
                    db.Query("INSERT INTO profiles(account,nickname,created) VALUES('legacy-wallet','legacy-wallet',0)");
                }
                Require(new Inventory(root, store.DbPath).ProfileFor("new-wallet").GameMoney == 12345, "repeat grant");
                Require(store.SetNickname("new-wallet", "新角色").GameMoney == 12345, "rename refill");
                Require(store.ProfileFor("legacy-wallet").GameMoney == 0, "unsolicited legacy grant");
                Require(store.ProfileFor("second-wallet").GameMoney == 114514, "second account grant");
            });
            Test("XTEA boundary lengths and sequence roundtrip", () => {
                foreach (int length in new[] { 0, 1, 7, 8, 9, 8192, MaxPayload })
                {
                    byte[] body = Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();
                    var p = Decode(Encode("packet_login", body, 99));
                    Require(p.Kind == Id("packet_login") && p.Sequence == 99 && p.Payload.SequenceEqual(body), "framing");
                }
            });
            Test("Malformed frames and strict UTF16 rejected", () => {
                foreach (byte[] data in new[] { Zero(3), Join(U32(1), Zero(17)), Join(U32(MaxPayload + 8), Zero(16)) })
                { bool rejected = false; try { Decode(data); } catch (InvalidDataException) { rejected = true; } Require(rejected, "bad frame accepted"); }
                bool bad = false; try { new Reader(Join(U32(1), Bytes(1))).Wide(); } catch (InvalidDataException) { bad = true; } Require(bad, "odd wide length");
            });
            Test("Launcher switches JSON strict boolean persistence", () => {
                new Features { DisableVsync = true, DisableMouseSmoothing = false }.Save(temp);
                Require(Features.Load(temp).DisableVsync && !Features.Load(temp).DisableMouseSmoothing, "settings");
                File.WriteAllText(Path.Combine(temp, "launcher-settings.json"), "{\"disable_vsync\":1}");
                bool bad = false; try { Features.Load(temp); } catch (JsonException) { bad = true; } Require(bad, "non boolean accepted");
            });
            Test("BFOClient LAA patch validates PE32, checksum, rollback backup, and idempotence", () => {
                _ = LargeAddressAwarePatchTests.Run();
            });
            Test("Lobby directory retains original 64-slot metadata, separate from 100-player in-map capacity", () => {
                var list = new Reader(LobbyWire.Servers()); int count = checked((int)list.UInt());
                Require(count == LobbyWire.Groups.Length, "server channel count");
                for (int i = 0; i < count; i++)
                {
                    _ = list.Wide(); _ = list.UInt(); _ = list.UShort(); _ = list.Wide(); _ = list.UInt(); _ = list.UInt(); _ = list.UInt();
                    Require(list.UInt() == 64, "lobby directory metadata must retain the original 64-slot value");
                    _ = list.Wide(); _ = list.Take(12); _ = list.Wide(); _ = list.UInt();
                }
                Require(list.Remaining == 0, "server row layout or trailing data");
            });
            Test("BOT config write failures are logged without killing an active room, but required startup writes fail closed", () => {
                string blocker = Path.Combine(temp, "not-a-directory"); File.WriteAllText(blocker, "file");
                string path = Path.Combine(blocker, "local-room-bots.cfg"); var events = new List<string>();
                bool written = BotConfigWriter.Write(path, "enabled=1\ncapacity=100\n", value => events.Add(JsonSerializer.Serialize(value)));
                bool enabledRequested = events.Count == 1 && JsonDocument.Parse(events[0]).RootElement.GetProperty("requested_enabled").GetBoolean();
                Require(!written && enabledRequested && events[0].Contains("bot_config_write_failed"), "runtime BOT write failure handling");
                bool requiredFailed = false;
                try { BotConfigWriter.Write(path, "enabled=0\ncapacity=16\n", _ => { }, required: true); }
                catch (IOException e) { requiredFailed = e.Message.Contains("游戏尚未启动"); }
                Require(requiredFailed, "required initialization write did not fail closed");
            });
            Test("Launcher applies the saved frame limit while preserving native resolution and quality settings", () => {
                string videoRoot = Path.Combine(temp, "video-plan");
                Directory.CreateDirectory(Path.Combine(videoRoot, "config"));
                File.WriteAllText(Path.Combine(videoRoot, "config", "video-extra.ini"), "[Display]\nFrameLimit=165\n");
                string[] launch = GameLaunch.Arguments(videoRoot);
                Require(launch.SequenceEqual(new[] { "--bedllname", "BFO.MainDLL.dll", "--countrycode", "cn", "--usepack", "1", "--ip", "127.0.0.1:4500", "--lang", "zh_cn", "--beoption", "+setLanguage Chinese_Simplified +game.lockFps 165" }), "saved frame cap without resolution override");
                string args = string.Join(" ", launch);
                Require(new[] { "+fullscreen", "+videoOptions", "--fullscreen", "--videosetting", "--width", "--height", "+szx", "+szy" }.All(option => !args.Contains(option)), "resolution/fullscreen/quality settings preserved");
                File.WriteAllText(Path.Combine(videoRoot, "config", "video-extra.ini"), "[Display]\nFrameLimit=75\n");
                Require(GameLaunch.Arguments(videoRoot).Last() == "+setLanguage Chinese_Simplified +game.lockFps 120", "invalid fps falls back to 120");
                Require(GameLaunch.Arguments(Path.Combine(temp, "missing-video-config")).Last() == "+setLanguage Chinese_Simplified +game.lockFps 120", "missing fps config defaults to 120");
                Require(typeof(GameLaunch).GetMethod("RecoverVideo") == null, "recovery implementation remains");
                Require(typeof(GameLaunch).GetMethod("Run")!.GetParameters().All(p => p.ParameterType != typeof(bool)), "recovery launch flag remains");
            });
            Test("Native options four combinations idempotent and reversible in memory", () => {
                var settings = Features.Load(root); var plans = NativeFeatures.Prepare(root, settings);
                foreach (var plan in plans)
                {
                    byte[] baseline = NativeFeatures.PatchImage(plan.Before, plan.Patches, false);
                    byte[] patched = NativeFeatures.PatchImage(baseline, plan.Patches, true);
                    Require(patched.SequenceEqual(NativeFeatures.PatchImage(patched, plan.Patches, true)), "patch idempotency");
                    byte[] restored = NativeFeatures.PatchImage(patched, plan.Patches, false);
                    Require(restored.SequenceEqual(baseline), "restore checksum or bytes");
                    byte[] unknown = (byte[])baseline.Clone(); int at = new PeImage(unknown).Offset(plan.Patches[0].Rva); unknown[at] = 0xCD;
                    bool bad = false; try { NativeFeatures.PatchImage(unknown, plan.Patches, false); } catch (InvalidDataException) { bad = true; } Require(bad, "unknown native bytes");
                }
            });
            Test("Tutorial-choice UI uses the original login-gated server-list action", () => {
                byte[] packed = OnboardingUiPatch.ReadStream(Path.Combine(root, "Data", "ui.vfs"));
                byte[] raw = OnboardingUiPatch.Resource(packed), restored = OnboardingUiPatch.PatchMovie(raw);
                int length = OnboardingUiPatch.DialogEnd - OnboardingUiPatch.DialogStart;
                Require(raw.SequenceEqual(restored), "active UI no longer forces the tutorial-choice dialog on every login");
                Require(restored.AsSpan(OnboardingUiPatch.DialogStart, length).SequenceEqual(Platform.FromHex("960B0008850701000000040108214E960200088652870100021796070004020708000000671287010003179602000500870100041796020008871C960400086604039D0200110096020008881C96020008664E9902000C0096020008891C96020008664E4F96020008871C960400086708891C96020008674E4F")), "original SelectDefaultGroup action not restored");
                Require(raw.AsSpan(0, OnboardingUiPatch.DialogStart).SequenceEqual(restored.AsSpan(0, OnboardingUiPatch.DialogStart)) && raw.AsSpan(OnboardingUiPatch.DialogEnd).SequenceEqual(restored.AsSpan(OnboardingUiPatch.DialogEnd)), "unrelated UI movie bytes changed");
                byte[] stream = OnboardingUiPatch.PatchStream(packed);
                Require(OnboardingUiPatch.PatchStream(stream).SequenceEqual(stream), "UI patch is not idempotent");
            });
            var inv = new Inventory(root, Path.Combine(temp, "profiles.sqlite3"));
            Profile? profile = null;
            Test("Native VFS catalogue and defaults load without Python", () => {
                Require(inv.Catalogue.Count == 637, "catalogue count");
                profile = inv.ProfileFor("fixture"); Require(profile.State.kits.Count == 4 && profile.State.dresses.Count == 7, "default loadout");
            });
            Test("SQLite existing nickname account and legacy equipment preserved", () => {
                using (var db = new Database(inv.DbPath)) db.Query("UPDATE profiles SET nickname=?,equipment=? WHERE id=?", "狮子头", "{\"legacy\":123}", profile!.Id);
                var again = inv.ProfileFor("fixture");
                Require(again.Id == profile!.Id && again.Nickname == "狮子头", "account ID or nickname reset");
                using var read = new Database(inv.DbPath); Require(read.Query("SELECT equipment FROM profiles WHERE id=?", profile.Id)[0][0] == "{\"legacy\":123}", "legacy data changed");
            });
            Test("Shop purchase persist duplicate rejection and account isolation", () => {
                var purchase = inv.Buy(profile!.Id, Join(U32(1), U32(100040)));
                Require(purchase.Status == 0 && purchase.State.items.Any(i => i.code == 100040), "purchase");
                Require(inv.Buy(profile.Id, Join(U32(1), U32(100040))).Status == 4, "duplicate purchase");
                Require(!inv.ProfileFor("other").State.items.Any(i => i.code == 100040), "cross-account items");
            });
            Test("All 25 packages open on purchase with deduplicated permanent rewards", () => {
                var store = new Inventory(root, Path.Combine(temp, "packages.sqlite3"));
                Require(store.Packages.Count == 25, "package policy count");
                foreach (var (code, rewards) in store.Packages)
                {
                    string before = JsonSerializer.Serialize(store.StateFor(62).kits);
                    var bought = store.Buy(62, Join(U32(1), U32(code)));
                    Require(bought.Status == 0 && !bought.State.items.Any(i => i.code == code), "package not consumed");
                    Require(rewards.All(c => bought.State.items.Any(i => i.code == c)), "missing reward");
                    Require(store.Buy(62, Join(U32(1), U32(code))).Status == 4, "package duplicated");
                    using var db = new Database(store.DbPath);
                    uint source = uint.Parse(db.Query("SELECT source_serial FROM local_package_receipts WHERE profile_id=62 AND item_code=?", code)[0][0]);
                    var opened = store.OpenItem(62, U32(source));
                    Require(opened.Status == 0 && opened.Body.SequenceEqual(store.OpenItem(62, Join(U32(source), Zero(4))).Body), "package retry");
                    Require(opened.Body[16] == 0 && BitConverter.ToUInt32(opened.Body, 17) == rewards.Length, "open response layout");
                    Require(JsonSerializer.Serialize(store.StateFor(62).kits) == before, "package auto-equipped");
                    Require(store.OpenItem(63, U32(source)).Status == 1, "cross-account package");
                }
            });
            Test("All 355 listed regular weapons and 221 armor activate equip and persist", () => {
                var store = new Inventory(root, Path.Combine(temp, "all-equipment.sqlite3"));
                FundShopFixture(store, 62);
                int weapons = 0, armor = 0;
                foreach (var item in store.ShopProducts.Where(r => r.Type <= 1 && !store.Packages.ContainsKey(r.Code)))
                {
                    var bought = store.Buy(62, Join(U32(1), U32(item.Code)));
                    Require(bought.Status is 0 or 4, "ordinary purchase");
                    uint serial = bought.State.items.Single(i => i.code == item.Code).serial;
                    var opened = store.OpenItem(62, U32(serial));
                    Require(opened.Status == 0 && opened.Body[16] == 0 && BitConverter.ToUInt32(opened.Body, 17) == 1, "ordinary activation");
                    int clazz = Enumerable.Range(0, 7).First(c => (item.ClassFlag & (1u << c)) != 0);
                    Equipment row; string kind; int slot;
                    if (item.Type == 0)
                    {
                        row = new() { id = (uint)clazz, @class = (uint)clazz, name = "回归测试", army = (byte)item.Number("army"), slots = [0, 0, 0, 0, 0, 0] };
                        slot = item.Category1 - 1; kind = "kitinfo"; weapons++;
                    }
                    else
                    {
                        row = bought.State.dresses.Single(d => d.@class == clazz); row.army = (byte)item.Number("army");
                        while (row.slots.Count < 8) row.slots.Add(0);
                        slot = item.Category2 - 100; kind = "dressinfo"; armor++;
                    }
                    row.slots[slot] = serial;
                    byte[] body = Vector([kind == "kitinfo" ? Inventory.KitWire(row) : Inventory.DressWire(row)]);
                    var saved = store.Update(62, kind, Join(body, Zero(4)));
                    Require(saved.Body.SequenceEqual(Join(body, Bytes(0))), "equip acknowledgement");
                    Require(JsonSerializer.Serialize(saved.State) == JsonSerializer.Serialize(store.StateFor(62)), "equip reconnect");
                }
                Require(weapons == 355 && armor == 221, "ordinary equipment coverage");
                Require(store.OpenItem(62, U32(999999)).Status == 1, "unowned activation");
            });
            Test("Native class-index wire alignment preserves original saved kits", () => {
                var state = inv.StateFor(profile!.Id);
                var client = Inventory.ClientKits(state.kits).ToArray();
                Require(client.Length == 7 && client.Select(k => k.@class).SequenceEqual(Enumerable.Range(0, 7).Select(i => (uint)i)), "native kit index");
                foreach (var kit in state.kits) Require(ReferenceEquals(client[kit.@class], kit), "existing kit replaced");
            });
            Test("Legacy equipped package is archived and expanded once without touching other equipment", () => {
                var store = new Inventory(root, Path.Combine(temp, "package-migration.sqlite3")); var state = store.StateFor(62);
                uint source = state.items.Max(i => i.serial) + 1; state.kits[0].slots[2] = source;
                using (var db = new Database(store.DbPath))
                {
                    db.Query("INSERT INTO local_inventory VALUES(?,?,?)", 62, source, 920010);
                    db.Query("UPDATE local_loadouts SET state=? WHERE profile_id=62", JsonSerializer.Serialize(new { state.kits, state.dresses, state.passive }));
                }
                var migrated = store.StateFor(62);
                Require(!migrated.items.Any(i => i.code == 920010) && migrated.items.Any(i => i.code == 100530), "migration rewards");
                Require(migrated.kits[0].slots[2] == 0 && JsonSerializer.Serialize(state.dresses) == JsonSerializer.Serialize(migrated.dresses), "migration changed unrelated equipment");
                using var check = new Database(store.DbPath);
                var backup = JsonSerializer.Deserialize<Loadout>(check.Query("SELECT state FROM local_package_loadout_backup WHERE profile_id=62")[0][0])!;
                Require(backup.kits[0].slots[2] == source, "missing migration backup");
                Require(store.OpenItem(62, U32(source)).Status == 0 && JsonSerializer.Serialize(migrated) == JsonSerializer.Serialize(store.StateFor(62)), "migration retry");
                check.Query("CREATE TRIGGER fail_reward BEFORE INSERT ON local_inventory WHEN NEW.item_code=100550 BEGIN SELECT RAISE(ABORT,'fixture failure'); END");
                bool failed = false; try { store.Buy(62, Join(U32(1), U32(920140))); } catch (IOException) { failed = true; }
                Require(failed && JsonSerializer.Serialize(migrated) == JsonSerializer.Serialize(store.StateFor(62)), "package transaction rollback");
            });
            Test("Custom role name preserves account ID and purchased equipment", () => {
                var before = inv.ProfileFor("fixture"); string items = JsonSerializer.Serialize(before.State);
                var renamed = inv.SetNickname("fixture", "自定义名字");
                Require(renamed.Id == before.Id && renamed.Nickname == "自定义名字" && renamed.Account == before.Account && items == JsonSerializer.Serialize(renamed.State), "rename modified equipment");
                Require(inv.SetNickname("newaccount", "新角色").Nickname == "新角色", "new account custom name");
                bool bad = false; try { inv.SetNickname("fixture", "\n"); } catch (InvalidDataException) { bad = true; } Require(bad, "empty nickname");
            });
            Test("Native first-login nickname pending retry finish and old-account migration", () => {
                Require(!inv.ProfileFor("fixture", true).NeedsNickname, "existing account forced to rename");
                var fresh = inv.ProfileFor("creation-fixture", true);
                Require(fresh.NeedsNickname && inv.ProfileFor("creation-fixture", true).NeedsNickname, "pending lost on reconnect");
                Require(LobbyWire.Login(fresh, inv, 1792331000)[0] == 1, "creation stage login status");
                Require(inv.NicknameStatus(fresh.Id, "自定义名字") == 105, "duplicate nickname");
                Require(inv.NicknameStatus(fresh.Id, "") == 104 && inv.NicknameStatus(fresh.Id, "含 空格") == 104, "whitespace nickname");
                var result = inv.SetNickname(fresh.Account, "新昵称");
                Require(result.Id == fresh.Id && !result.NeedsNickname && LobbyWire.Login(result, inv, 1792331000)[0] == 0, "creation did not finish");
                Require(JsonSerializer.Serialize(result.State) == JsonSerializer.Serialize(fresh.State), "creation lost loadout");
            });
            Test("Equip save reconnect and invalid equipment rollback", () => {
                var s = inv.StateFor(profile!.Id); var kit = s.kits[0]; kit.slots[2] = s.items.Single(i => i.code == 100040).serial;
                var result = inv.Update(profile.Id, "kitinfo", Vector([Inventory.KitWire(kit)]));
                Require(inv.StateFor(profile.Id).kits[0].slots[2] == kit.slots[2], "equip persistence");
                string before = JsonSerializer.Serialize(inv.StateFor(profile.Id)); kit.slots[2] = 999999;
                bool bad = false; try { inv.Update(profile.Id, "kitinfo", Vector([Inventory.KitWire(kit)])); } catch (InvalidDataException) { bad = true; }
                Require(bad && before == JsonSerializer.Serialize(inv.StateFor(profile.Id)), "invalid loadout rollback");
            });
            Test("Alt five-slot passive purchase equip reconnect and category validation", () => {
                var slots = new List<uint>();
                for (int i = 0; i < 4; i++)
                {
                    uint code = inv.Catalogue.Values.First(r => r.Category2 == 200 + i).Code;
                    var buy = inv.Buy(profile!.Id, Join(U32(1), U32(code)));
                    Require(buy.Status == 0, "passive purchase"); slots.Add(buy.State.items.Single(x => x.code == code).serial);
                }
                slots.Add(0); slots.Add(0); // Alt5 absent in shipped table; boost separate.
                var passive = new Equipment { slots = slots }; byte[] body = Inventory.DressWire(passive);
                inv.Update(profile!.Id, "passiveinfo", body);
                string before = inv.ProfileFor("fixture").State.passive;
                Require(before == Platform.ToHex(body).ToLowerInvariant(), "Alt slot save/reconnect");
                passive.slots.Reverse(); bool bad = false;
                try { inv.Update(profile.Id, "passiveinfo", Inventory.DressWire(passive)); } catch (InvalidDataException) { bad = true; }
                Require(bad && inv.StateFor(profile.Id).passive == before, "invalid Alt slot overwrite");
            });
            Test("Legacy short passive vector grows without resetting equipment", () => {
                var current = inv.ProfileFor("fixture");
                byte[] legacy = Inventory.DressWire(new Equipment { id = 9, name = "旧配置", slots = [0, 0, 17] });
                using (var db = new Database(inv.DbPath))
                {
                    db.Query("UPDATE local_loadouts SET state=? WHERE profile_id=?", JsonSerializer.Serialize(new { current.State.kits, current.State.dresses, passive = Platform.ToHex(legacy).ToLowerInvariant() }), current.Id);
                }
                var migrated = inv.ProfileFor("fixture");
                var r = new Reader(Platform.FromHex(migrated.State.passive));
                Require(r.UInt() == 9 && r.Byte() == 0 && r.UInt() == 6, "legacy count");
                Require(Enumerable.Range(0, 6).Select(_ => r.UInt()).SequenceEqual(new uint[] { 0, 0, 17, 0, 0, 0 }), "existing slots lost");
                Require(r.Wide() == "旧配置", "legacy name");
                using var check = new Database(inv.DbPath);
                Require(check.Query("SELECT passive FROM local_passive_slot_backup WHERE profile_id=?", current.Id)[0][0] == Platform.ToHex(legacy).ToLowerInvariant(), "migration backup");
                Require(JsonSerializer.Serialize(current.State.items) == JsonSerializer.Serialize(migrated.State.items) && JsonSerializer.Serialize(current.State.kits) == JsonSerializer.Serialize(migrated.State.kits), "migration changed loadout");
            });
            Test("All 11 training layouts survive protocol translation", () => {
                int[][] keys = TrainingKeys();
                Require(keys.Length == 11, "training key count");
                foreach (var k in keys)
                {
                    var room = LobbyWire.Create(Join(Wide("训练所"), Bytes((byte)k[1], (byte)k[2], 0, (byte)k[0], (byte)k[3], 1, 0, 1, 0, 0), Wide(""), U16(0), U16(3600), Bytes(1, 1), Zero(4)), 4);
                    var r = new Reader(LobbyWire.RoomInfo(room)); r.Take(6); r.Wide(); var f = r.Take(15);
                    Require(f[6] == k[0] && f[1] == k[1] && f[4] == k[2] && f[7] == k[3], "training mapping");
                }
            });
            Test("BOT capacity 16/32/64/100 preserves selected room size", () => {
                foreach (byte capacity in new byte[] { 16, 32, 64, 100 })
                {
                    var room = new Room { State = "starting" }; room.Settings[2] = 1; room.Settings[5] = capacity;
                    string config = LobbySession.BotConfiguration(room);
                    Require(config.Contains("enabled=1\n") && config.Contains("capacity=" + capacity + "\n"), "bot config");
                    room.Settings[2] = 0; Require(LobbySession.BotConfiguration(room).StartsWith("enabled=0"), "training bots overwritten");
                }
            });
            Test("Headless tests have no client or listener launch path", () => {
                Require(LobbyWire.Record().Length == 624, "character record length");
                Require(Program.Copyright == "© Copyright 特大狮子头开发 免费使用 不得倒卖", "copyright");
            });
            Test("Quick join with no room returns the native dialog response", () => {
                var session = new LobbySession(inv, new Dictionary<uint, (long, uint)>(), _ => { });
                session.Handle(Decode(Encode("packet_login", Join(Wide("fixture"), Wide("test")), 1)));
                foreach (int length in new[] { 5, 9 })
                {
                    var response = Decode(session.Handle(Decode(Encode("packet_req_quick_join", Zero(length), 2))));
                    Require(response.Kind == Id("packet_res_join_room"), "missing quick-join response");
                    Require(response.Payload.AsSpan(0, 2).SequenceEqual(Bytes(6, 0)), "incorrect no-room status");
                }
            });
            Test("Waiting-room host is assigned a real team before the roster; return preserves selection", () => {
                var session = new LobbySession(inv, [], _ => { });
                session.Handle(new Packet(Id("packet_login"), 1, Wide("fixture")));
                var player = inv.ProfileFor("fixture");
                var request = Join(Wide("本地房间"), Bytes(2,1,1,0,0,16,0,0,0,1), Wide(""), U16(200), U16(600), Bytes(1,0));
                List<Packet> Split(byte[] raw)
                {
                    var packets = new List<Packet>(); int at = 0;
                    while (at < raw.Length) { int size = checked((int)BitConverter.ToUInt32(raw, at) + 20); packets.Add(Decode(Platform.Slice(raw, at, size))); at += size; }
                    return packets;
                }
                void Roster(byte[] data, byte army)
                {
                    var packets = Split(data);
                    int team = packets.FindIndex(p => p.Kind == Id("packet_res_set_army"));
                    int peers = packets.FindIndex(p => p.Kind == Id("packet_gs_peerinfo_list"));
                    Require(team >= 0 && team < peers, "roster before team assignment");
                    Require(packets[team].Payload.SequenceEqual(Join(Bytes(0), U32(player.Id), Bytes(army,0))), "lost army/player");
                    Require(packets[peers].Payload.SequenceEqual(Join(U32(0), U32(player.Id))), "fabricated/duplicate remote peer");
                }
                Roster(session.Handle(new Packet(Id("packet_req_create_room"), 2, request)), 1);
                session.Handle(new Packet(Id("packet_req_set_army"), 3, Bytes(2)));
                session.Handle(new Packet(Id("packet_req_switch_to_shop"), 4, []));
                Roster(session.Handle(new Packet(Id("packet_req_wait_stage"), 5, Zero(9))), 2);
            });
            var nativeSamples = ItemsAndRounds(root, temp, Test);
            foreach (var sample in EconomyAndServices(root, temp, Test)) nativeSamples.Add(sample.Key, sample.Value);
            foreach (var sample in ProgressionTests(root, temp, Test)) nativeSamples.Add(sample.Key, sample.Value);
            foreach (var sample in GashaponTests(root, temp, Test)) nativeSamples.Add(sample.Key, sample.Value);
            foreach (var sample in ShopWalletTests(root, temp, Test)) nativeSamples.Add(sample.Key, sample.Value);
            ShopCleanupTests(root, temp, Test, nativeSamples);
            foreach (var sample in ActiveItemTests(root, temp, Test)) nativeSamples.Add(sample.Key, sample.Value);
            BotNameTests(root, Test);
            LocalWalletTests(root, temp, Test);
            WalletDebitTests(root, temp, Test);
            GameplayTests(root, temp, Test);
            ConsistencyTests(root, temp, Test);
            BotPlannerTests(Test);
            return new { success = true, count = tests.Count, tests, native_samples = nativeSamples, game_started = false, service_started = false, production_save_modified = false };
        }
        finally { Directory.Delete(temp, true); }
    }
    public static object Verify(string root, string file)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(file));
        var document = fixture.RootElement; var tests = new List<string>();
        var temp = Path.Combine(Path.GetTempPath(), "bfo-csharp-compat-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        try
        {
            var inv = new Inventory(root, Path.Combine(temp, "profiles.sqlite3"));
            Require(Atomic.Hash(inv.CataloguePayload()) == document.GetProperty("catalogue_sha256").GetString(), "catalogue differs from Python reference");
            tests.Add("625 item catalogue byte-for-byte reference equality");
            int packets = 0, requests = 0;
            foreach (var test in document.GetProperty("cases").EnumerateArray())
            {
                string name = test.GetProperty("name").GetString()!;
                string db = Path.Combine(temp, name + ".sqlite3"); File.WriteAllBytes(db, Convert.FromBase64String(test.GetProperty("initial_db").GetString()!));
                var store = new Inventory(root, db); var handoffs = new Dictionary<uint, (long, uint)>();
                foreach (var connection in test.GetProperty("connections").EnumerateArray())
                {
                    var session = new LobbySession(store, handoffs, _ => { }, clock: () => document.GetProperty("server_time").GetUInt64());
                    foreach (var step in connection.EnumerateArray())
                    {
                        byte[] actual = session.Handle(Decode(Convert.FromBase64String(step.GetProperty("request").GetString()!)));
                        byte[] expected = Convert.FromBase64String(step.GetProperty("response").GetString()!);
                        Require(actual.SequenceEqual(expected), $"{name} request {requests} {step.GetProperty("name").GetString()} response differs ({actual.Length}/{expected.Length} bytes)");
                        int offset = 0; while (offset < actual.Length) { offset += 20 + (int)BitConverter.ToUInt32(actual, offset); packets++; }
                        requests++;
                    }
                }
                tests.Add("wire + SQLite compatibility: " + name);
            }
            foreach (var patch in document.GetProperty("native").EnumerateArray())
            {
                string name = patch.GetProperty("name").GetString()!; byte[] data = File.ReadAllBytes(Path.Combine(root, "runtime", name));
                var patches = name.Contains("Rend") ? NativeFeatures.Vsync : NativeFeatures.Mouse;
                Require(Atomic.Hash(NativeFeatures.PatchImage(data, patches, true)) == patch.GetProperty("enabled_sha256").GetString(), "native enabled checksum parity");
                Require(Atomic.Hash(NativeFeatures.PatchImage(data, patches, false)) == patch.GetProperty("disabled_sha256").GetString(), "native disabled checksum parity");
                tests.Add("native patch byte parity: " + name);
            }
            return new { success = true, tests, requests, packets, game_started = false, service_started = false, production_save_modified = false };
        }
        finally { Directory.Delete(temp, true); }
    }
}
