using LudeonTK;
using UnityEngine;
using Verse;

namespace StorytellerFixture;

public sealed class FixtureStatusWindow : Window
{
    public FixtureStatusWindow()
    {
        doCloseX = true;
    }

    public override Vector2 InitialSize => new(420f, 220f);

    public override void DoWindowContents(Rect inRect)
    {
        var listing = new Listing_Standard();
        listing.Begin(inRect);
        Text.Font = GameFont.Medium;
        listing.Label("Subcore Fixture Status");
        Text.Font = GameFont.Small;
        listing.Gap(8f);
        listing.Label($"Fixture version: {StorytellerComp_FixturePacing.FixtureVersion()}");
        listing.Label($"Game ticks: {Find.TickManager?.TicksGame ?? 0}");
        listing.End();
    }

    [DebugAction("SubcoreFixture", "Open status window", actionType = DebugActionType.Action, allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void OpenStatusWindow()
    {
        Find.WindowStack.Add(new FixtureStatusWindow());
    }
}
