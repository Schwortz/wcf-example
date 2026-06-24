using System.Net;
using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WcfServiceLib;
using Xunit;

namespace ServiceHostConsole.Tests;

// WebApplicationFactory<Program> is used here to boot Program.cs via its TestServer pipeline,
// which exercises the actual service configuration. A separate real-Kestrel app is also started
// on an ephemeral port so that WCF System.ServiceModel clients can connect via TCP.
// WebApplicationFactory's internal EnsureServer() requires IServer to be TestServer and throws
// InvalidCastException if replaced with Kestrel, so the two transports must coexist.

/// <summary>
/// Test fixture that (a) spins up Program.cs via <see cref="WebApplicationFactory{Program}"/>
/// to exercise the real entry-point pipeline, and (b) starts a parallel Kestrel host on an
/// OS-assigned ephemeral port so WCF <see cref="System.ServiceModel.ChannelFactory{T}"/>
/// clients can connect over a real TCP socket.
/// </summary>
public sealed class CalculatorWebApplicationFactory
    : WebApplicationFactory<Program>, IAsyncLifetime
{
    private WebApplication? _kestrelApp;

    /// <summary>Base URL of the real Kestrel endpoint, e.g. "http://127.0.0.1:54321".</summary>
    public string KestrelAddress { get; private set; } = string.Empty;

    async Task IAsyncLifetime.InitializeAsync()
    {
        // Boot Program.cs via WebApplicationFactory to exercise the real startup pipeline.
        _ = CreateClient();

        // Start a parallel Kestrel host on an ephemeral port for WCF TCP clients.
        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Kestrel:Endpoints:Http:Url"] = "http://127.0.0.1:0",
        });

        builder.Services.AddServiceModelServices();
        builder.Services.AddServiceModelMetadata();
        builder.Services.AddTransient<CalculatorService>();

        _kestrelApp = builder.Build();

        ((IApplicationBuilder)_kestrelApp).UseServiceModel(serviceModel =>
        {
            serviceModel.AddService<CalculatorService>(opts =>
                opts.DebugBehavior.IncludeExceptionDetailInFaults = true);
            serviceModel.AddServiceEndpoint<CalculatorService, ICalculatorService>(
                new BasicHttpBinding(), "CalculatorService");
        });

        var smb = _kestrelApp.Services.GetRequiredService<ServiceMetadataBehavior>();
        smb.HttpGetEnabled = true;
        smb.HttpsGetEnabled = false;

        await _kestrelApp.StartAsync();

        KestrelAddress = _kestrelApp.Services
            .GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        if (_kestrelApp is not null)
        {
            await _kestrelApp.StopAsync();
            await _kestrelApp.DisposeAsync();
        }
        Dispose();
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

public class CalculatorServiceIntegrationTests : IClassFixture<CalculatorWebApplicationFactory>
{
    private readonly CalculatorWebApplicationFactory _factory;

    public CalculatorServiceIntegrationTests(CalculatorWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private CalculatorServiceClient CreateWcfClient()
    {
        var endpointAddress = new System.ServiceModel.EndpointAddress(
            new Uri($"{_factory.KestrelAddress}/CalculatorService"));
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
        var response = await http.GetAsync($"{_factory.KestrelAddress}/CalculatorService?wsdl");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/xml", response.Content.Headers.ContentType?.MediaType ?? string.Empty);
    }
}
