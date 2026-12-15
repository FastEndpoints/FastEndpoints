namespace OpenApi;

public class HttpSnapshotTests(Fixture App) : TestBase<Fixture>
{
    static readonly bool _updateSnapshots = false;

    [Theory]
    [InlineData("Initial Release", "release-0.http")]
    [InlineData("Release 1.0", "release-1.http")]
    [InlineData("Release 2.0", "release-2.http")]
    [InlineData("ReleaseVersioning - v0", "release-versioning-v0.http")]
    [InlineData("ReleaseVersioning - v1", "release-versioning-v1.http")]
    [InlineData("ReleaseVersioning - v2", "release-versioning-v2.http")]
    [InlineData("ReleaseVersioning - v3", "release-versioning-v3.http")]
    public async Task release_http_matches_snapshot(string document, string fileName)
    {
        var http = await App.GetHttpFileContentAsync(document, Cancellation);

        if (await UpdateSnapshotIfEnabled(fileName, http))
            Assert.Fail("Snapshot updated! Turn off snapshot updating to run tests...");

        var snapshot = await File.ReadAllTextAsync(SnapshotFiles.ForFramework(fileName), Cancellation);
        Assert.Equal(Normalize(snapshot), Normalize(http));
    }

    static string Normalize(string content)
        => content.Replace("\r\n", "\n");

    // ReSharper disable once UnusedMember.Local
    static async Task<bool> UpdateSnapshotIfEnabled(string httpFileName, string httpContent)
    {
        if (!_updateSnapshots)
            return false;

        var destination = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", SnapshotFiles.ForFramework(httpFileName)));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllTextAsync(destination, httpContent);

        return true;
    }
}