using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WcfServiceLib;
using Xunit;

namespace ServiceHostConsole.Tests;

/// <summary>
/// WebApplicationFactory that overrides CreateHost to add a real Kestrel listener on an
/// OS-assigned ephemeral port (port 0), bypassing the in-memory TestServer. This exercises
/// the actual Program.cs pipeline end-to-end over a real TCP connection.
/// </summary>
public class RealKestrelWebApplicationFactory : WebApplicationFactory<Program>
{
    public string ServerAddress { get; private set; } = string.Empty;

    protected override IHost CreateHost(IHostBuilder builder)
    {
        // Suppress the fixed port 8080 from appsettings.json so it does not conflict with
        // the port-0 binding we add below. Setting the value to empty string removes the
        // endpoint from the Kestrel configuration; adding it LAST ensures it wins over
        // values already loaded from appsettings.json.
        builder.ConfigureWebHost(wb =>
        {
            wb.UseSetting("Kestrel:Endpoints:Http:Url", "");
            wb.UseKestrel(opts => opts.Listen(IPAddress.Loopback, 0));
        });

        builder.ConfigureAppConfiguration((_, cfg) =>
            cfg.AddInMemoryCollection(new[] { KeyValuePair.Create<string, string?>("Kestrel:Endpoints:Http:Url", "") }));

        var host = builder.Build();
        host.Start();

        ServerAddress = host.Services
            .GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();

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
        _ = factory.Services; // Force WebApplicationFactory to call CreateHost and populate ServerAddress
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
        // Use a plain HttpClient with the real TCP address — NOT _factory.CreateClient()
        // which routes through the in-memory TestServer pipe.
        using var http = new HttpClient();
        var response = await http.GetAsync($"{_factory.ServerAddress}/CalculatorService?wsdl");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/xml", response.Content.Headers.ContentType?.MediaType ?? string.Empty);
    }
}
