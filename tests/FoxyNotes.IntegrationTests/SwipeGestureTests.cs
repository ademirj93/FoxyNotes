using FoxyNotes.UI.Controls;
using Xunit;

namespace FoxyNotes.IntegrationTests;

public sealed class SwipeGestureTests
{
    [Fact]
    public void Swipe_Movement_Should_Never_Allow_Tap_To_Open_Note()
    {
        // Any drag exceeding 8px slop (horizontal, diagonal, or vertical) locks out tap
        Assert.True(SwipeHoldActionCard.HasExceededTapSlop(-12, 0));
        Assert.True(SwipeHoldActionCard.HasExceededTapSlop(-25, 22));
        Assert.False(SwipeHoldActionCard.HasExceededTapSlop(-3, 4));

        // Slight diagonal thumb swipes still engage horizontal swipe cleanly
        Assert.True(SwipeHoldActionCard.ShouldStartHorizontalSwipe(-25, 22));
        Assert.False(SwipeHoldActionCard.ShouldStartHorizontalSwipe(-5, 30));

        // Once dragged or swiping, tap release NEVER opens the note
        Assert.False(SwipeHoldActionCard.ShouldTriggerTap(
            exceededTapSlop: true,
            isSwiping: false,
            longPressTriggered: false,
            initialOffsetX: 0,
            currentOffsetX: 0,
            elapsedMs: 120));

        Assert.False(SwipeHoldActionCard.ShouldTriggerTap(
            exceededTapSlop: false,
            isSwiping: true,
            longPressTriggered: false,
            initialOffsetX: 0,
            currentOffsetX: -35,
            elapsedMs: 150));

        // Clean stationary tap opens the note
        Assert.True(SwipeHoldActionCard.ShouldTriggerTap(
            exceededTapSlop: false,
            isSwiping: false,
            longPressTriggered: false,
            initialOffsetX: 0,
            currentOffsetX: 0,
            elapsedMs: 140));
    }

    [Fact]
    public void Swipe_Tray_Snap_Threshold_Should_Open_And_Close_Smoothly()
    {
        Assert.True(SwipeHoldActionCard.ShouldKeepTrayOpen(wasSwiping: true, initialOffsetX: 0, currentOffsetX: -30));
        Assert.False(SwipeHoldActionCard.ShouldKeepTrayOpen(wasSwiping: true, initialOffsetX: 0, currentOffsetX: -15));
        Assert.False(SwipeHoldActionCard.ShouldKeepTrayOpen(wasSwiping: true, initialOffsetX: -78, currentOffsetX: -50));
        Assert.True(SwipeHoldActionCard.ShouldKeepTrayOpen(wasSwiping: true, initialOffsetX: -78, currentOffsetX: -70));
    }
}
