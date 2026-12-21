// FileFluss Windows fork — GPL-3.0-or-later.
using FileFluss.App.ViewModels;
using FileFluss.Core.Models;

namespace FileFluss.App.Tests;

public sealed class SidebarCapacityTests
{
    [Fact]
    public void CapacityUpdatesNotifyBindingsAndUnknownLimitsHaveNoBar()
    {
        var entry = new SidebarEntry { Kind = SidebarEntryKind.Account, Title = "Fixture" };
        Assert.False(entry.HasCapacity);
        var changed = new List<string?>();
        entry.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        entry.Capacity = CloudStorageQuota.FromCapacity(5,100);
        Assert.True(entry.HasCapacity);
        Assert.True(entry.HasCapacityLimit);
        Assert.Equal(0.95,entry.CapacityUsedFraction);
        Assert.True(entry.IsCapacityLow);
        Assert.NotEmpty(entry.CapacityText);
        Assert.Contains(nameof(SidebarEntry.CapacityText), changed);
        Assert.Contains(nameof(SidebarEntry.CapacityUsedFraction), changed);
        Assert.Contains(nameof(SidebarEntry.HasCapacityLimit), changed);
        entry.Capacity = new CloudStorageQuota(5,null);
        Assert.True(entry.HasCapacity);
        Assert.False(entry.HasCapacityLimit);
        Assert.False(entry.IsCapacityLow);
        entry.Capacity = null;
        Assert.False(entry.HasCapacity);
        Assert.Empty(entry.CapacityText);
    }
}
