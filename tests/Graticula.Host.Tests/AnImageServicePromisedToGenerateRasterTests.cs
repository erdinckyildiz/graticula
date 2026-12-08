using System;
using System.IO;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Graticula.Host.Tests;

/// <summary>
/// ADR-325 §5.12 and §5.7: the image service the portal's createService promises a GenerateRaster run, and the file a
/// stopped server leaves half-written.
/// </summary>
public sealed class AnImageServicePromisedToGenerateRasterTests
{
    private static readonly Guid Member = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();

    [Fact]
    public void A_promise_is_only_the_members_it_was_made_to_and_lapses_after_an_hour_unless_written()
    {
        FakeTimeProvider clock = new();
        RasterOutputReservations held = new(clock);
        string id = held.Reserve(Member, "dem_slope", null)!;

        Assert.Equal("dem_slope", held.Find(id, Member)!.Name);
        Assert.Null(held.Find(id, Other));
        Assert.False(held.Release(id, Other));

        clock.Advance(RasterOutputReservations.Lifetime + TimeSpan.FromSeconds(1));
        Assert.Null(held.Find(id, Member));

        string kept = held.Reserve(Member, "dem_aspect", null)!;
        held.Fulfil(kept, "hosted/dem_aspect");
        clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal("hosted/dem_aspect", held.Find(kept, Member)!.Made);
    }

    [Fact]
    public void Details_given_before_the_run_are_kept_and_merged_and_a_written_one_takes_no_more()
    {
        RasterOutputReservations held = new(new FakeTimeProvider());
        string id = held.Reserve(Member, "x", null)!;

        held.Describe(id, new ItemDetails("A summary", null, null));
        held.Describe(id, new ItemDetails(null, "A description", "dem,slope"));
        Assert.Equal(new ItemDetails("A summary", "A description", "dem,slope"), held.Find(id, Member)!.Details);

        held.Fulfil(id, "hosted/x");
        held.Describe(id, new ItemDetails("Later", null, null));
        Assert.Equal("A summary", held.Find(id, Member)!.Details!.Snippet);
    }

    [Fact]
    public void A_member_holds_at_most_twenty_unwritten_promises_and_deleting_one_frees_it()
    {
        RasterOutputReservations held = new(new FakeTimeProvider());
        string first = held.Reserve(Member, "n0", null)!;

        for (int i = 1; i < RasterOutputReservations.PerMember; i++)
        {
            Assert.NotNull(held.Reserve(Member, $"n{i}", null));
        }

        Assert.Null(held.Reserve(Member, "one_more", null));
        Assert.NotNull(held.Reserve(Other, "theirs", null));
        Assert.True(held.Release(first, Member));
        Assert.NotNull(held.Reserve(Member, "one_more", null));
    }

    [Fact]
    public void A_half_written_output_a_day_old_is_removed_and_a_recent_one_or_a_finished_one_is_not()
    {
        string directory = Path.Combine(Path.GetTempPath(), "g4r-sweep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            string old = Path.Combine(directory, "a.tif" + RasterAnalysisRunner.Writing);
            string recent = Path.Combine(directory, "b.tif" + RasterAnalysisRunner.Writing);
            string finished = Path.Combine(directory, "c.tif");

            foreach (string path in new[] { old, recent, finished })
            {
                File.WriteAllBytes(path, [1]);
            }

            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
            File.SetLastWriteTimeUtc(finished, DateTime.UtcNow.AddDays(-2));

            RasterAnalysisRunner.SweepAbandoned(directory);

            Assert.False(File.Exists(old));
            Assert.True(File.Exists(recent));
            Assert.True(File.Exists(finished));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
