namespace BfoOffline;

internal sealed partial class Inventory
{
    private static void OnboardingSchema(Database db) => db.Query("CREATE TABLE IF NOT EXISTS local_onboarding (profile_id INTEGER PRIMARY KEY, pending INTEGER NOT NULL CHECK(pending IN (0,1)))");
    // At-most-once per account, independent of nickname, level, registry history,
    // login reconnects or server handoffs. Old saves default to already shown.
    internal bool ClaimTutorialPrompt(Profile profile)
    {
        if (profile.NeedsNickname) return false;
        using var db = new Database(DbPath); bool show = false;
        db.Transaction(() => {
            OnboardingSchema(db);
            var rows = db.Query("SELECT pending FROM local_onboarding WHERE profile_id=?", profile.Id);
            show = rows.Count == 1 && rows[0][0] == "1";
            db.Query("INSERT OR REPLACE INTO local_onboarding VALUES(?,0)", profile.Id);
        });
        return show;
    }
}
