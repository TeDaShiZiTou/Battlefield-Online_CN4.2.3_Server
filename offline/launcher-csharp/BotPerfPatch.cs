using System.Diagnostics;
using System.Text;

namespace BfoOffline;

// Reversible high-bot-count CPU optimizations using only verified native knobs:
//   1. `settings.vfs` `sound.con` (verified in `BFO.MainDLL.dll`):
//        - `sound-obstruction-reuse-frames` (RVA 0xA93F40, engine default 0) -> 4
//        - `sound-obstruction-max-reuse-frames` (RVA 0xA93F60, default 15) -> 12
//        - `sound-raylength` (RVA 0x70F5FA, was 17) -> 12
//      Reuses 3D audio occlusion raycasts across frames instead of re-casting
//      every gunshot/footstep/explosion every single frame on the main thread.
//   2. `ai.vfs` `aidefaultmultiplayer.ai` (verified in `BFO.AIDLL.dll`):
//        - Restores native `aiSettings.setViewDistance 350` (reverts earlier 180
//          nerf that shrank AI detection radius and made bots feel blind/passive)
//          while preserving `aiSettings.setBotSkill 1.0`.
//   Unverified AIDLL quotient/interleave knobs are intentionally left untouched.
internal static class BotPerfPatch
{
    private const string SoundMarker = "rem === BFOL_PERF_V1 ===";
    private const string SoundTargetRay = "vars.set sound-raylength 17";
    private const string SoundNewRay = "vars.set sound-raylength 12";
    private const string SoundBlock =
        "\r\n" + SoundMarker + "\r\n" +
        "vars.set sound-obstruction-reuse-frames 4\r\n" +
        "vars.set sound-obstruction-max-reuse-frames 12\r\n";

    private const string AiNativeView = "aiSettings.setViewDistance 350";
    private const string AiNerfedView = "aiSettings.setViewDistance 180";

    private static string ReplaceLineEndingAgnostic(string text, string from, string to)
    {
        return text.Replace(from, to);
    }

    internal static string TransformSoundCon(string text, bool install)
    {
        if (install)
        {
            string result = text;
            if (result.Contains(SoundTargetRay, StringComparison.Ordinal))
                result = ReplaceLineEndingAgnostic(result, SoundTargetRay, SoundNewRay);
            if (!result.Contains(SoundMarker, StringComparison.Ordinal))
            {
                if (!result.EndsWith("\n", StringComparison.Ordinal)) result += "\r\n";
                result += SoundBlock;
            }
            return result;
        }
        else
        {
            string result = text;
            if (result.Contains(SoundBlock, StringComparison.Ordinal))
                result = result.Replace(SoundBlock, "");
            else if (result.Contains(SoundMarker, StringComparison.Ordinal))
            {
                int idx = result.IndexOf("\r\n" + SoundMarker, StringComparison.Ordinal);
                if (idx < 0) idx = result.IndexOf("\n" + SoundMarker, StringComparison.Ordinal);
                if (idx < 0) idx = result.IndexOf(SoundMarker, StringComparison.Ordinal);
                if (idx >= 0) result = result.Substring(0, idx);
            }
            if (result.Contains(SoundNewRay, StringComparison.Ordinal))
                result = result.Replace(SoundNewRay, SoundTargetRay);
            return result;
        }
    }

    // Restores native 350m AI view distance when present as the legacy 180m tweak.
    internal static string TransformAiDefault(string text, bool install)
    {
        _ = install;
        return text.Contains(AiNerfedView, StringComparison.Ordinal)
            ? text.Replace(AiNerfedView, AiNativeView)
            : text;
    }

    private static string ExtractEntryText(byte[] archive, string entryName)
    {
        var (_, _, entries) = EafsArchive.ReadDirectory(archive);
        var e = entries.FirstOrDefault(x => string.Equals(x.Name, entryName, StringComparison.OrdinalIgnoreCase));
        if (string.IsNullOrEmpty(e.Name))
            throw new InvalidDataException($"missing {entryName} in archive");
        return Encoding.ASCII.GetString(EafsArchive.Extract(archive, e));
    }

    internal static bool IsSoundInstalled(byte[] settingsVfs)
    {
        string text = ExtractEntryText(settingsVfs, "sound.con");
        return text.Contains(SoundMarker, StringComparison.Ordinal)
            && text.Contains("vars.set sound-obstruction-reuse-frames 4", StringComparison.Ordinal)
            && text.Contains(SoundNewRay, StringComparison.Ordinal);
    }

    internal static bool IsAiNativeView(byte[] aiVfs)
    {
        string text = ExtractEntryText(aiVfs, "aidefaultmultiplayer.ai");
        return text.Contains(AiNativeView, StringComparison.Ordinal)
            && !text.Contains(AiNerfedView, StringComparison.Ordinal);
    }

    internal static byte[] PatchSettingsVfs(byte[] before, bool install = true)
    {
        string text = ExtractEntryText(before, "sound.con");
        string next = TransformSoundCon(text, install);
        if (string.Equals(text, next, StringComparison.Ordinal)) return (byte[])before.Clone();
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["sound.con"] = Encoding.ASCII.GetBytes(next),
        };
        return EafsArchive.RebuildWithReplacements(before, replacements, new Dictionary<string, byte[]>());
    }

    internal static byte[] PatchAiVfs(byte[] before, bool install = true)
    {
        string text = ExtractEntryText(before, "aidefaultmultiplayer.ai");
        string next = TransformAiDefault(text, install);
        if (string.Equals(text, next, StringComparison.Ordinal)) return (byte[])before.Clone();
        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["aidefaultmultiplayer.ai"] = Encoding.ASCII.GetBytes(next),
        };
        return EafsArchive.RebuildWithReplacements(before, replacements, new Dictionary<string, byte[]>());
    }

    internal static object Describe(byte[] settingsVfs, byte[] aiVfs)
    {
        bool soundOn = IsSoundInstalled(settingsVfs);
        bool aiNative = IsAiNativeView(aiVfs);
        return new
        {
            sound_installed = soundOn,
            ai_installed = aiNative,
            ai_native_restored = aiNative,
            installed = soundOn && aiNative,
            sound_obstruction_reuse_frames = soundOn ? 4 : 0,
            sound_obstruction_max_reuse_frames = soundOn ? 12 : 15,
            sound_raylength = soundOn ? 12 : 17,
            ai_view_distance = aiNative ? 350 : 180,
        };
    }

    internal static object Install(string root, bool install)
    {
        foreach (string name in new[] { "BFOClient", "BFOClient_r" })
            foreach (var process in Process.GetProcessesByName(name)) { using (process) { throw new IOException("请先退出游戏，再更新性能优化补丁。"); } }
        string settingsPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "settings.vfs"));
        string aiPath = Path.GetFullPath(Path.Combine(root, "runtime", "mods", "bfo", "ai.vfs"));
        foreach (string p in new[] { settingsPath, aiPath })
            for (FileSystemInfo? item = new FileInfo(p); item != null; item = item is FileInfo fi ? fi.Directory : ((DirectoryInfo)item).Parent)
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("运行资源必须位于单机版私有目录：" + p);

        byte[] settingsBefore = File.ReadAllBytes(settingsPath), settingsAfter = PatchSettingsVfs(settingsBefore, install);
        byte[] aiBefore = File.ReadAllBytes(aiPath), aiAfter = PatchAiVfs(aiBefore, install);
        bool settingsChanged = !settingsBefore.SequenceEqual(settingsAfter);
        bool aiChanged = !aiBefore.SequenceEqual(aiAfter);
        string? settingsBak = null, aiBak = null;
        if (settingsChanged)
        {
            settingsBak = Path.Combine(root, "evidence", "launcher-feature-backups", "settings.vfs." + Atomic.Hash(settingsBefore) + ".bak");
            if (!File.Exists(settingsBak)) Atomic.Write(settingsBak, settingsBefore);
            else if (!File.ReadAllBytes(settingsBak).SequenceEqual(settingsBefore)) throw new IOException("settings.vfs 备份校验失败。");
            Atomic.Write(settingsPath, settingsAfter);
        }
        if (aiChanged)
        {
            aiBak = Path.Combine(root, "evidence", "launcher-feature-backups", "ai.vfs." + Atomic.Hash(aiBefore) + ".bak");
            if (!File.Exists(aiBak)) Atomic.Write(aiBak, aiBefore);
            else if (!File.ReadAllBytes(aiBak).SequenceEqual(aiBefore)) throw new IOException("ai.vfs 备份校验失败。");
            Atomic.Write(aiPath, aiAfter);
        }
        return new
        {
            success = true,
            settings_changed = settingsChanged,
            ai_changed = aiChanged,
            settings_backup = settingsBak,
            ai_backup = aiBak,
            status = Describe(settingsAfter, aiAfter),
        };
    }
}
