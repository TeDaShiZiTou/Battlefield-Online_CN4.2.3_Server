using System.Text;
using System.Text.RegularExpressions;

namespace BfoOffline;

internal static partial class SelfTests
{
    private static void BotNameTests(string root, Action<string, Action> test)
    {
        byte[] archive = File.ReadAllBytes(Path.Combine(root, "runtime", "mods", "bfo", "localization.vfs"));
        byte[] before = BotNames.Resource(archive), after = BotNames.PatchResource(before);
        test("BOT pool contains renamed aliases and all 13 requested additions in 100 unique native slots", () => {
            var names = BotNames.Names(after);
            Require(names.Length == 100 && names.Distinct().Count() == 100 && names.SequenceEqual(BotNames.Pool), "BOT coverage");
            Require(BotNames.Requested.Length == 31 && BotNames.Requested.All(names.Contains), "missing requested BOT names");
            Require(!names.Contains("姜狗") && !names.Contains("马云") && names.Contains("姜狗子") && names.Contains("马云善"), "old aliases remain");
        });
        test("BOT edit preserves indexed lengths, other localization rows and all non-Chinese columns", () => {
            string Text(byte[] b) => Encoding.Unicode.GetString(b);
            string Normalize(byte[] b) => Regex.Replace(Text(b), @"(?m)^BOTNAME_[0-9]+\t[^\r\n]*", m => {
                string[] f = m.Value.Split('\t'); f[6] = "<BOT_NAME>"; return string.Join("\t", f);
            });
            Require(before.Length == after.Length && Normalize(before) == Normalize(after), "non-name localization changed");
            Require(BotNames.PatchResource(after).SequenceEqual(after), "BOT resource not idempotent");
        });
        test("C# BOT archive compression roundtrips within its allocation and preserves every outside byte", () => {
            byte[] patched = BotNames.PatchArchive(archive);
            Require(patched.Length == archive.Length && BotNames.Resource(patched).SequenceEqual(after), "compressed BOT payload");
            Require(archive.Take(BotNames.Offset).SequenceEqual(patched.Take(BotNames.Offset)) && archive.Skip(BotNames.Offset + BotNames.Allocation).SequenceEqual(patched.Skip(BotNames.Offset + BotNames.Allocation)), "unrelated archive region changed");
            Require(BotNames.PatchArchive(patched).SequenceEqual(patched), "BOT archive not idempotent");
        });
    }
}
