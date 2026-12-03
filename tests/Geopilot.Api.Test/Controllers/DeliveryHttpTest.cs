using Geopilot.Api.Authorization;
using System.Net;
using System.Net.Http.Headers;

namespace Geopilot.Api.Controllers;

/// <summary>
/// The list of deliveries as the administration calls it, through routing and model binding.
/// </summary>
[TestClass]
public class DeliveryHttpTest
{
    [TestMethod]
    public async Task ListTakesWhatTheAdministrationSends()
    {
        var response = await GetListAsync("page=0&pageSize=25");

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [TestMethod]
    [DataRow("page=-1&pageSize=25")]
    [DataRow("page=1000001&pageSize=25")]
    [DataRow("page=0&pageSize=0")]
    [DataRow("page=0&pageSize=101")]
    public async Task ListRejectsAPageOutOfBounds(string query)
    {
        var response = await GetListAsync(query);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> GetListAsync(string query)
    {
        using var installation = new JwtTestApp();
        using var client = installation.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", JwtTestTokenBuilder.CreateValidAdminToken());

        return await client.GetAsync($"/api/v1/delivery?{query}");
    }
}
