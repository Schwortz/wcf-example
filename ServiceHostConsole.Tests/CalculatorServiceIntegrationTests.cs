using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using WcfServiceLib;
using Xunit;

namespace ServiceHostConsole.Tests;

/// <summary>
/// WebApplicationFactory that replaces the default TestServer with a real Kestrel server
/// bound to an OS-assigned ephemeral port. The host is built from the actual Program.cs
/// pipeline — UseKestrel() is registered after UseTestServer() so Kestrel wins.
/// WCF System.ServiceModel clients require a real TCP socket and cannot use TestServer.
/// </summary>
public class RealKestrelWebApplicationFactory : WebApplicationFactory<Program>
{
    public string ServerAddress { get; private set; } = string.Empty;

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // UseTestServer() was already registered by WebApplicationFactory before this call.
        // Adding UseKestrel() last overrides it — Kestrel wins as the active server.
        builder.ConfigureWebHost(webHostBuilder =>
        {
            webHostBuilder.UseKestrel(opts => opts.Listen(IPAddress.Loopback, 0));
            // Clear the Kestrel:Endpoints config from appsettings.json so port 0 takes effect
            webHostBuilder.UseSetting("Kestrel:Endpoints:Http:Url", "");
        });

        var host = builder.Build();
        host.Start();

        // Read the port that the OS assigned
        var server = host.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>();
        ServerAddress = addresses!.Addresses.First();

        return host;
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
