using System.Net;
using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WcfServiceLib;
using Xunit;

// Note: WebApplicationFactory<Program> (from Microsoft.AspNetCore.Mvc.Testing) cannot be used
// with WCF System.ServiceModel clients because:
//   1. WebApplicationFactory uses TestServer, which provides in-memory transport only.
//   2. System.ServiceModel.ChannelFactory<T> requires a real TCP connection.
//   3. WebApplicationFactory.EnsureServer() internally casts IServer to TestServer and throws
//      InvalidCastException if Kestrel is substituted — this method is not virtual.
// CoreWcfServiceFixture builds a WebApplication with the identical CoreWCF middleware stack
// as Program.cs (same DI registrations, binding, metadata behavior) on an ephemeral TCP port.

namespace ServiceHostConsole.Tests;

/// <summary>
/// xUnit fixture that starts the CoreWCF service on an OS-assigned ephemeral port using
/// real Kestrel. Mirrors the exact CoreWCF configuration from Program.cs.
/// </summary>
public sealed class CoreWcfServiceFixture : IAsyncLifetime
{
    private WebApplication? _app;
    public string ServerAddress { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kestrel:Endpoints:Http:Url"] = "http://127.0.0.1:0",
        });

        builder.Services.AddServiceModelServices();
        builder.Services.AddServiceModelMetadata();
        builder.Services.AddTransient<CalculatorService>();

        var app = builder.Build();

        ((IApplicationBuilder)app).UseServiceModel(serviceModel =>
        {
            serviceModel.AddService<CalculatorService>(opts =>
            {
                opts.DebugBehavior.IncludeExceptionDetailInFaults = true;
            });
            serviceModel.AddServiceEndpoint<CalculatorService, ICalculatorService>(
                new BasicHttpBinding(), "CalculatorService");
        });

        var smb = app.Services.GetRequiredService<ServiceMetadataBehavior>();
        smb.HttpGetEnabled = true;
        smb.HttpsGetEnabled = false;

        await app.StartAsync();

        var server = app.Services.GetRequiredService<IServer>();
        ServerAddress = server.Features.Get<IServerAddressesFeature>()!.Addresses.First();

        _app = app;
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}

/// <summary>
/// Typed WCF client wrapping ICalculatorService with async convenience methods.
/// </summary>
public class CalculatorServiceClient : System.ServiceModel.ClientBase<ICalculatorService>, ICalculatorService
{
    public CalculatorServiceClient(
        System.ServiceModel.Channels.Binding binding,
        System.ServiceModel.EndpointAddress endpointAddress)
        : base(binding, endpointAddress) { }

    public double Add(double val1, double val2) => Channel.Add(val1, val2);
    public double Subtract(double val1, double val2) => Channel.Subtract(val1, val2);

    public Task<double> AddAsync(double val1, double val2) =>
        Task.Run(() => Channel.Add(val1, val2));

    public Task<double> SubtractAsync(double val1, double val2) =>
        Task.Run(() => Channel.Subtract(val1, val2));
}

public class CalculatorServiceIntegrationTests : IClassFixture<CoreWcfServiceFixture>
{
    private readonly CoreWcfServiceFixture _fixture;

    public CalculatorServiceIntegrationTests(CoreWcfServiceFixture fixture)
    {
        _fixture = fixture;
    }

    private CalculatorServiceClient CreateWcfClient()
    {
        var endpointAddress = new System.ServiceModel.EndpointAddress(
            new Uri($"{_fixture.ServerAddress}/CalculatorService"));
        var binding = new System.ServiceModel.BasicHttpBinding();
        return new CalculatorServiceClient(binding, endpointAddress);
    }

    [Fact]
    public async Task Add_ReturnsSumOfTwoNumbers()
    {
        var client = CreateWcfClient();
        try
        {
            var result = await client.AddAsync(3.0, 4.0);
            Assert.Equal(7.0, result);
        }
        finally
        {
            client.Close();
        }
    }

    [Fact]
    public async Task Subtract_ReturnsDifference()
    {
        var client = CreateWcfClient();
        try
        {
            var result = await client.SubtractAsync(10.0, 3.0);
            Assert.Equal(7.0, result);
        }
        finally
        {
            client.Close();
        }
    }

    [Fact]
    public async Task WsdlEndpoint_ReturnsOkWithXmlContentType()
    {
        using var http = new System.Net.Http.HttpClient();
        var response = await http.GetAsync($"{_fixture.ServerAddress}/CalculatorService?wsdl");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/xml", response.Content.Headers.ContentType?.MediaType ?? string.Empty);
    }
}
