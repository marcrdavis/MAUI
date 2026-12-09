using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MoveItAutomationUI.Services.Configuration;
using MoveItAutomationUI.Services.MoveIt;

namespace MoveItAutomationUI.Tests.MoveIt;

public sealed class TaskGridCommandResponseTests
{
    private const string RepCode = "Missing RepCode value in command response";

    [Fact]
    public async Task InventoryReadRetriesExactlyOnceAndReturnsAuthoritativeRows()
    {
        using var fixture = new Fixture((_, index) => index == 1 ? Error(RepCode) : Reply("""{"items":[{"ID":"101","Name":"Cloned Task"}]}"""));
        var tasks = await fixture.Rest.GetTaskGridDefinitionsAsync();
        Assert.Single(tasks);
        Assert.Equal("101", tasks[0]["ID"]!.ToString());
        Assert.Equal(2, fixture.Requests.Count);
        Assert.All(fixture.Requests, request => Assert.Equal(("GET", "/api/v1/tasks"), request));
    }

    [Fact]
    public async Task RepeatedIncompleteResponseStillFailsInsteadOfReturningAnEmptyInventory()
    {
        using var fixture = new Fixture((_, _) => Error(RepCode));
        var error = await Assert.ThrowsAsync<MoveItApiException>(() => fixture.Rest.GetTaskGridDefinitionsAsync());
        Assert.Contains(RepCode, error.Message);
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Fact]
    public async Task InventoryPolicyDoesNotMultiplyTheExistingImportRowRetry()
    {
        using var scope = MoveItImportRowRetryScope.Enter();
        using var fixture = new Fixture((_, _) => Error(RepCode));
        await Assert.ThrowsAsync<MoveItApiException>(() => fixture.Rest.GetTaskGridDefinitionsAsync());
        Assert.Equal(2, fixture.Requests.Count);
    }

    [Theory]
    [InlineData("Other server failure", 500)]
    [InlineData(RepCode, 403)]
    [InlineData(RepCode, 400)]
    [InlineData("Permission denied", 403)]
    public async Task OtherErrorsRetainTheirOriginalFailureWithoutRetry(string message, int status)
    {
        using var fixture = new Fixture((_, _) => Error(message, (HttpStatusCode)status));
        var error = await Assert.ThrowsAsync<MoveItApiException>(() => fixture.Rest.GetTaskGridDefinitionsAsync());
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.Single(fixture.Requests);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("checkout")]
    [InlineData("release")]
    [InlineData("editor-read")]
    public async Task WritesCheckoutAndEditorReadsAreNeverRetriedByThisInventoryPolicy(string operation)
    {
        using var fixture = new Fixture((_, _) => Error(RepCode));
        Task Run() => operation switch
        {
            "save" => fixture.Rest.UpdateTaskAsync("101", new()),
            "checkout" => fixture.Rest.CheckoutTaskV0Async("101"),
            "release" => fixture.Rest.ReleaseTaskCheckoutV0Async("101"),
            _ => fixture.Rest.GetTaskAsync("101")
        };
        await Assert.ThrowsAsync<MoveItApiException>(Run);
        Assert.Single(fixture.Requests);
    }

    [Fact]
    public async Task CancellationStopsBeforeTheReadRetry()
    {
        using var cancellation = new CancellationTokenSource();
        using var fixture = new Fixture((_, _) => { cancellation.Cancel(); return Error(RepCode); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Rest.GetTaskGridDefinitionsAsync(cancellation.Token));
        Assert.Single(fixture.Requests);
    }

    private static HttpResponseMessage Error(string message, HttpStatusCode status = HttpStatusCode.InternalServerError)
        => new(status) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { message }), Encoding.UTF8, "application/json") };
    private static HttpResponseMessage Reply(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Fixture : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> respond;
        public List<(string Method, string Path)> Requests { get; } = [];
        public MoveItRestClient Rest { get; }
        public Fixture(Func<HttpRequestMessage, int, HttpResponseMessage> respond)
        {
            this.respond = respond;
            var session = DispatchProxy.Create<IMoveItSessionService, SessionProxy>();
            Rest = new(this, session, ConfigurationStartupState.Capture(new ConfigurationBuilder().Build()), null!, NullLogger<MoveItRestClient>.Instance);
        }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add((request.Method.Method, request.RequestUri!.AbsolutePath));
            return Task.FromResult(respond(request, Requests.Count));
        }
    }

    public class SessionProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(nameof(IMoveItSessionService.Get), method!.Name);
            return new MoveItSessionState { WebAdminUrl = "https://grid.test", Username = "tester", AccessToken = "test-token", AccessTokenExpiresUtc = DateTimeOffset.UtcNow.AddHours(1) };
        }
    }
}
