using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using NativeAotChecker.Endpoints.Json;

namespace NativeAotCheckerTests;

public class JsonTests(App app) : TestBase<App>
{
    [Fact]
    public async Task Json_Serialization_With_Http_Post()
    {
        var (rsp, res) = await app.Client.POSTAsync<JsonPostEndpoint, JsonPostRequest, JsonPostResponse>(
                             new()
                             {
                                 FirstName = "Jane",
                                 LastName = "Doe"
                             });

        rsp.IsSuccessStatusCode.ShouldBeTrue();
        res.Message.ShouldBe("Hello Jane Doe!");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"nickname":null,"count":0,"active":false}""")]
    [InlineData("""{"display_name":"Jane","addresses":[{"city":"Kandy"}]}""")]
    public async Task Patch_Round_Trips_Only_Supplied_Fields(string json)
    {
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var rsp = await app.Client.PatchAsync("partial-update", content, Cancellation);
        var body = await rsp.Content.ReadAsStringAsync(Cancellation);

        rsp.StatusCode.ShouldBe(HttpStatusCode.OK, body);
        JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(body)).ShouldBeTrue(body);
    }

    [Fact]
    public async Task Patch_Validates_Supplied_Fields()
    {
        using var content = new StringContent("""{"display_name":""}""", Encoding.UTF8, "application/json");
        using var rsp = await app.Client.PatchAsync("partial-update", content, Cancellation);
        var body = await rsp.Content.ReadAsStringAsync(Cancellation);

        rsp.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);
        JsonNode.Parse(body)!["errors"]!["display_name"].ShouldNotBeNull();
    }
}