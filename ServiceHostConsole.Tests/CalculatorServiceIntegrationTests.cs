using System.Net;
using System.Net.Sockets;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WcfServiceLib;
using Xunit;

namespace ServiceHostConsole.Tests;

/// <summary>
/// WebApplicationFactory that starts a real Kestrel server on an ephemeral port
/// alongside the default TestServer. WCF System.ServiceModel clients require a
/// real TCP socket and cannot use TestServer's in-memory transport.
///
/// Implementation: override CreateHost to build a second, independent
/// WebApplication on an ephemeral port (identical to Program.cs) and hold onto
/// its address. The TestServer host is returned to satisfy WebApplicationFactory's
/// contract; the real Kestrel host is kept alive until Dispose.
/// </summary>
public class RealKestrelWebApplicationFactory : WebApplicationFactory<Program>
{
    private WebApplication? _kestrelApp;

    public string ServerAddress { get; private set; } = string.Empty;

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Build the default TestServer host — required by WebApplicationFactory.
        var testHost = builder.Build();
        testHost.Start();

        // Build a second, independent host that runs the full CoreWCF stack
        // on a real Kestrel listener bound to an OS-assigned ephemeral port.
        int port = GetFreePort();
        ServerAddress = $"http://127.0.0.1:{port}";

        var kestrelBuilder = WebApplication.CreateBuilder(Array.Empty<string>());
        kestrelBuilder.Configuration["Kestrel:Endpoints:Http:Url"] = ServerAddress;

        kestrelBuilder.Services.AddServiceModelServices();
        kestrelBuilder.Services.AddServiceModelMetadata();
        kestrelBuilder.Services.AddTransient<CalculatorService>();

        _kestrelApp = kestrelBuilder.Build();

        ((IApplicationBuilder)_kestrelApp).UseServiceModel(sm =>
        {
            sm.AddService<CalculatorService>(opts =>
                opts.DebugBehavior.IncludeExceptionDetailInFaults = true);
            sm.AddServiceEndpoint<CalculatorService, ICalculatorService>(
                new CoreWCF.BasicHttpBinding(), "CalculatorService");
        });

        var smb = _kestrelApp.Services.GetRequiredService<ServiceMetadataBehavior>();
        smb.HttpGetEnabled = true;
        smb.HttpsGetEnabled = false;

        _kestrelApp.StartAsync().GetAwaiter().GetResult();

        return testHost;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _kestrelApp is not null)
        {
            _kestrelApp.StopAsync().GetAwaiter().GetResult();
            _kestrelApp.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        base.Dispose(disposing);
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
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

public class CalculatorServiceIntegrationTests : IClassFixture<RealKestrelWebApplicationFactory>
{
    private readonly RealKestrelWebApplicationFactory _factory;

    public CalculatorServiceIntegrationTests(RealKestrelWebApplicationFactory factory)
    {
        _factory = factory;
        // Force WebApplicationFactory to initialize (calls CreateHost, starts Kestrel).
        _ = factory.CreateClient();
    }

    private CalculatorServiceClient CreateWcfClient()
    {
        var endpointAddress = new System.ServiceModel.EndpointAddress(
            new Uri($"{_factory.ServerAddress}/CalculatorService"));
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
        var response = await http.GetAsync($"{_factory.ServerAddress}/CalculatorService?wsdl");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/xml", response.Content.Headers.ContentType?.MediaType ?? string.Empty);
    }
}
