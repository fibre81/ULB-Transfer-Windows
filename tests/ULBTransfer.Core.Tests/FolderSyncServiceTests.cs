using ULBTransfer.Core.Models;
using ULBTransfer.Core.Services;

namespace ULBTransfer.Core.Tests;

public class FolderSyncServiceTests
{
    private static FileItem File(string name, long size, DateTime? mod = null) =>
        new() { Name = name, Path = "/l/" + name, Size = size, ModificationDate = mod };
    private static FileItem Dir(string name) =>
        new() { Name = name, Path = "/l/" + name, IsDirectory = true };

    [Fact]
    public void ComputePlan_LtrMirror_DeletesRightOnly()
    {
        var left = new[] { File("a.txt", 1) };
        var right = new[] { File("a.txt", 1), File("old.txt", 2) };
        var plan = FolderSyncService.ComputePlan(left, right, SyncDirection.LtrMirror);
        Assert.Contains(plan, p => p.Kind == SyncActionKind.DeleteOnRight && p.RightItem?.Name == "old.txt");
    }

    [Fact]
    public void ComputePlan_TypeConflict_IsExcluded()
    {
        var left = new[] { File("x", 1) };
        var right = new[] { Dir("x") };
        var plan = FolderSyncService.ComputePlan(left, right, SyncDirection.LtrUpdate);
        var conflict = plan.Single(p => p.Kind == SyncActionKind.TypeConflict);
        Assert.False(conflict.IsIncluded);
    }

    [Fact]
    public void ComputePlan_LtrUpdate_OnlyNewerSourceUpdates()
    {
        var older = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newer = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var left = new[] { File("f.txt", 10, newer) };
        var right = new[] { File("f.txt", 10, older) };
        var plan = FolderSyncService.ComputePlan(left, right, SyncDirection.LtrUpdate);
        Assert.Contains(plan, p => p.Kind == SyncActionKind.UpdateLeftToRight);

        var plan2 = FolderSyncService.ComputePlan(right, left, SyncDirection.LtrUpdate); // source older
        Assert.DoesNotContain(plan2, p => p.Kind == SyncActionKind.UpdateLeftToRight);
    }

    [Fact]
    public void ComputePlan_ExcludesDefaults()
    {
        var left = new[] { File(".DS_Store", 1), File(".git", 1), File("ok.txt", 1) };
        var plan = FolderSyncService.ComputePlan(left, Array.Empty<FileItem>(), SyncDirection.LtrUpdate);
        Assert.Single(plan);
        Assert.Equal("ok.txt", plan[0].RelativePath);
    }
}
