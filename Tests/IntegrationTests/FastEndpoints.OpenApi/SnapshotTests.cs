namespace OpenApi;

public class SnapshotTests(Fixture App) : TestBase<Fixture>
{
    static readonly bool _updateSnapshots = false;

    [Theory]
    [InlineData("Initial Release", "release-0.json")]
    [InlineData("Release 1.0", "release-1.json")]
    [InlineData("Release 2.0", "release-2.json")]
    [InlineData("ReleaseVersioning - v0", "release-versioning-v0.json")]
    [InlineData("ReleaseVersioning - v1", "release-versioning-v1.json")]
    [InlineData("ReleaseVersioning - v2", "release-versioning-v2.json")]
    [InlineData("ReleaseVersioning - v3", "release-versioning-v3.json")]
    public async Task release_json_matches_snapshot(string document, string fileName)
    {
        var json = await App.GetDocumentJsonAsync(document);

        if (await UpdateSnapshotIfEnabled(fileName, json))
            Assert.Fail("Snapshot updated! Turn off snapshot updating to run tests...");

        var snapshot = await ReadReleaseSnapshotAsync(fileName, Cancellation);
        JsonSnapshotComparer.AssertMatches(json, snapshot);
    }

    static Task<string> ReadReleaseSnapshotAsync(string fileName, CancellationToken ct)
        => File.ReadAllTextAsync(SnapshotFiles.ForFramework(fileName), ct);

    static async Task<bool> UpdateSnapshotIfEnabled(string jsonFileName, string jsonContent)
    {
        if (!_updateSnapshots)
            return false;

        var destination = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", SnapshotFiles.ForFramework(jsonFileName)));
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        await File.WriteAllTextAsync(destination, jsonContent);

        return true;
    }
}