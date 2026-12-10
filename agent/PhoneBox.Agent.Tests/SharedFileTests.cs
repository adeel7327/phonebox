using System.Text;
using PhoneBox.Agent;
using Xunit;

/// <summary>
/// #1559: Claude Code saves ~/.claude/.credentials.json through a temp file. A reader that holds the file without
/// FileShare.Delete makes Windows refuse to delete it (EBUSY in Node and Bun), so a save that removes the old file
/// before moving the new one into place fails and the renewed token stays in the temp file. A plain rename over an open
/// file fails on Windows whatever the reader shares, so that case is not asserted here.
/// </summary>
public sealed class SharedFileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phonebox-shared-file-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private (string Path, string Tmp) Credentials()
    {
        var path = Path.Combine(_dir, ".credentials.json");
        File.WriteAllText(path, """{"claudeAiOauth":{"refreshToken":"old"}}""");
        var tmp = path + ".tmp.1234";
        File.WriteAllText(tmp, """{"claudeAiOauth":{"refreshToken":"new"}}""");
        return (path, tmp);
    }

    [Fact]
    public void TheOwnerCanDeleteAndReplaceTheFileWhileItIsBeingRead()
    {
        var (path, tmp) = Credentials();
        using (var reading = SharedFile.OpenRead(path))
        {
            var first = new byte[8];
            reading.ReadExactly(first); // the read is under way when the owner saves

            File.Delete(path);
            File.Move(tmp, path);

            // the open read goes on with the file it opened; the name already holds the new one
            var rest = new StreamReader(reading).ReadToEnd();
            Assert.Equal("""{"claudeAiOauth":{"refreshToken":"old"}}""", Encoding.UTF8.GetString(first) + rest);
            Assert.Contains("\"new\"", SharedFile.ReadAllText(path));
        }
        Assert.False(File.Exists(tmp));
        Assert.Contains("\"new\"", SharedFile.ReadAllText(path));
    }

    [Fact]
    public void AReadWithoutDeleteSharingBlocksTheDeleteOnWindows()
    {
        // the control: without it the test above would pass on Windows for the wrong reason
        if (!OperatingSystem.IsWindows()) return;
        var (path, _) = Credentials();
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Record.Exception(() => File.Delete(path));
            Assert.True(ex is IOException or UnauthorizedAccessException, $"expected the delete to be refused, got {ex?.GetType().Name ?? "no error"}");
        }
        Assert.Contains("\"old\"", File.ReadAllText(path));
    }

    [Fact]
    public async Task TheAsyncReadLeavesTheFileFreeAndMatchesFileReadAllText()
    {
        var (path, tmp) = Credentials();
        Assert.Equal(await File.ReadAllTextAsync(path), await SharedFile.ReadAllTextAsync(path));
        File.Move(tmp, path, overwrite: true); // nothing is left open after the read
        Assert.Contains("\"new\"", await SharedFile.ReadAllTextAsync(path));
    }

    [Fact]
    public void AByteOrderMarkIsDroppedLikeFileReadAllText()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{\"hooks\":{}}\r\nsecond\nthird", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Assert.Equal(File.ReadAllText(path), SharedFile.ReadAllText(path));
        Assert.Equal(File.ReadAllLines(path), SharedFile.ReadAllLines(path));
        Assert.Equal(File.ReadAllBytes(path), SharedFile.ReadAllBytes(path));
        Assert.StartsWith("{", SharedFile.ReadAllText(path));
    }

    [Fact]
    public void AMissingFileThrowsLikeFileReadAllText()
    {
        Assert.Throws<FileNotFoundException>(() => SharedFile.ReadAllText(Path.Combine(_dir, "none.json")));
        Assert.Throws<DirectoryNotFoundException>(() => SharedFile.ReadAllText(Path.Combine(_dir, "no", "none.json")));
    }
}
