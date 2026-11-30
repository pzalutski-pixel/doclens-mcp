using System.Globalization;
using System.Text;
using FluentAssertions;

namespace DocLensMcp.Tests;

/// <summary>
/// A file read while it is saved. The version a fetch hands back is what the next sync compares the listing with, so
/// bytes stored under a version newer than themselves are never read again until the file changes once more, while
/// every answer says the corpus is complete. A fetch therefore pairs its bytes only with the version they were read
/// at, and opens the file so that an editor saving it is not refused. A symbolic link is versioned by the file it
/// leads to, so an edit there is seen.
/// </summary>
public sealed class ReadWhileSavedTests : IDisposable
{
    /// <summary>How many saves the writer makes while the file is read over and over.</summary>
    private const int Saves = 600;

    /// <summary>How many reads are made at the least, so a fast writer cannot end the test before the reads have said anything.</summary>
    private const int Reads = 200;

    /// <summary>The save style that replaces the file with one written beside it.</summary>
    private const int Replaced = 2;

    private readonly TestCorpus _corpus = TestCorpus.Copy();

    public void Dispose() => _corpus.Dispose();

    private FileSystemConnector Connector() => new(_corpus.Root, TestConnectors.Settings());

    /// <summary>
    /// An editor that holds the file open for writing, as one does while it saves in place, shares it for reading
    /// only. A fetch that shared it for reading alone would be refused by that handle; one that shares writing too
    /// reads it.
    /// </summary>
    [Fact]
    public async Task AFileAnEditorHoldsOpenForWriting_IsStillRead()
    {
        var path = _corpus.SourcePath("docs/workers.md");
        var text = await File.ReadAllBytesAsync(path);
        await using var editor = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);

        var payload = await Connector().FetchAsync("docs/workers.md", CancellationToken.None);

        payload.Content.ToArray().Should().Equal(text);
    }

    /// <summary>
    /// A writer saves the file over and over, each version a different length, the three ways editors save: in place,
    /// by deleting it and writing it anew, and by replacing it with a file written beside it. Meanwhile it is fetched
    /// over and over. Every payload's version must state the length of the bytes it came with: a version taken after
    /// the read could describe a save that landed during it. A fetch may find the file gone or barred for a moment, or
    /// give up on one that would not hold still, saying so. A save in place or by deleting is never refused for the reader's
    /// sake; a replace can be, on Windows, while any handle to the file is open, which no reader can share away.
    /// </summary>
    [Fact]
    public async Task AFileSavedWhileItIsRead_IsHandedBackOnlyWithItsOwnVersion()
    {
        var path = _corpus.SourcePath("docs/workers.md");
        var connector = Connector();
        using var stop = new CancellationTokenSource();
        var refused = new List<string>();
        var saves = 0;
        var writer = Task.Run(() =>
        {
            for (var version = 1; !stop.IsCancellationRequested; version++)
            {
                var text = "# Workers\n\n" + new string('w', version % 4000) + "\n";
                try
                {
                    Save(path, text, version % 3);
                    Interlocked.Increment(ref saves);
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && version % 3 != Replaced)
                {
                    lock (refused)
                        refused.Add(ex.GetType().Name + ": " + ex.Message);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A replace refused while the file is open; the next save tries again.
                }
            }
        });

        var mismatched = new List<string>();
        var unsettled = 0;
        var read = 0;
        var spent = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            for (; (Volatile.Read(ref saves) < Saves || read < Reads) && spent.Elapsed < TimeSpan.FromSeconds(30) && mismatched.Count == 0;
                 read++)
            {
                try
                {
                    var payload = await connector.FetchAsync("docs/workers.md", CancellationToken.None);
                    if (SizeOf(payload.Signal) != payload.Content.Length)
                        mismatched.Add($"{payload.Signal} came with {payload.Content.Length} bytes");
                }
                catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException)
                {
                    // Between a delete and the write after it the file is not there, and while a delete or a replace
                    // is under way Windows refuses to open it; the read fails, and the next sync reads it again.
                }
                catch (IOException ex) when (ex.Message.Contains("changed while it was read", StringComparison.Ordinal))
                {
                    unsettled++;
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
            await writer.WaitAsync(TimeSpan.FromSeconds(30));
        }

        mismatched.Should().BeEmpty("a payload's version is the version its bytes were read at");
        refused.Should().BeEmpty("a save in place or by deleting is never refused because the file is being read");
        saves.Should().BeGreaterThanOrEqualTo(Saves, $"the writer must save while the file is read, and {read} reads saw {saves}");
        unsettled.Should().BeLessThan(read / 2, "most reads find the file settled");
    }

    /// <summary>
    /// A symbolic link's own entry states the link's size and time, which an edit to the file it leads to does not
    /// move. The listing and the fetch both read the version of the file at the end of the chain, so they agree, and
    /// an edit there moves it.
    /// </summary>
    [Fact]
    public async Task AFileLink_IsVersionedByTheFileItLeadsTo()
    {
        var target = _corpus.SourcePath("notes/glossary.md");
        var link = _corpus.SourcePath("linked.md");
        var problem = PlatformLinks.TryLinkFile(link, target);
        if (problem != null)
        {
            PlatformLinks.RefusedByThePlatform(problem);
            return;
        }

        var connector = Connector();
        var listed = (await connector.ListAsync(CancellationToken.None)).Items.Single(i => i.Id == "linked.md");
        listed.Signal.Should().Be(FileSystemConnector.Signal(new FileInfo(target)), "the version is the target's");

        await File.AppendAllTextAsync(target, "\nOne more term.\n");
        File.SetLastWriteTimeUtc(target, new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        var edited = (await connector.ListAsync(CancellationToken.None)).Items.Single(i => i.Id == "linked.md");
        edited.Signal.Should().Be(FileSystemConnector.Signal(new FileInfo(target)), "an edit to the target moves the link's version");
        edited.Signal.Should().NotBe(listed.Signal);

        var payload = await connector.FetchAsync("linked.md", CancellationToken.None);
        payload.Signal.Should().Be(edited.Signal, "the fetch versions the file as the listing does, so the next sync skips it");
        Encoding.UTF8.GetString(payload.Content.Span).Should().EndWith("One more term.\n");
    }

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/> in place (0), by deleting it first (1), or by replacing it (2).</summary>
    private static void Save(string path, string text, int style)
    {
        switch (style)
        {
            case 0:
                File.WriteAllText(path, text);
                break;
            case 1:
                File.Delete(path);
                File.WriteAllText(path, text);
                break;
            default:
                File.WriteAllText(path + ".save", text);
                File.Move(path + ".save", path, overwrite: true);
                break;
        }
    }

    private static long SizeOf(string signal) =>
        long.Parse(signal[(signal.IndexOf(";size:", StringComparison.Ordinal) + 6)..], CultureInfo.InvariantCulture);
}
