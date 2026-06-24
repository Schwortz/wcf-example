using System.Net;
using System.Net.Sockets;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using WcfServiceLib;
using Xunit;

namespace ServiceHostConsole.Tests;

/// <summary>
/// Test fixture that starts the CoreWCF service on a real Kestrel TCP listener
/// and tears it down after the test class finishes.  The service is configured
/// identically to Program.cs so the integration tests exercise the same stack.
///
/// A plain WebApplicationFactory&lt;Program&gt; with its default in-memory transport
/// cannot be used here because the WCF System.ServiceModel.Http client requires a
/// real TCP socket.  Instead we build a WebApplication directly, which gives us
/// full control over the bind URL while exercising the same ASP.NET Core / CoreWCF
/// pipeline that Program.cs sets up.
/// </summary>
public sealed class CoreWcfServiceFixture : IAsyncLifetime
{
    private WebApplication? _app;

    /// <summary>Base URL the service listens on, e.g. "http://127.0.0.1:54321"</summary>
    public string BaseUrl { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        int port = GetFreePort();
        BaseUrl = $"http://127.0.0.1:{port}";

        var builder = WebApplication.CreateBuilder(Array.Empty<string>());

        // appsettings.json defines Kestrel:Endpoints:Http:Url = http://localhost:8080.
        // Override it in configuration so Kestrel binds to our chosen ephemeral port.
        builder.Configuration["Kestrel:Endpoints:Http:Url"] = BaseUrl;

        builder.Services.AddServiceModelServices();
        builder.Services.AddServiceModelMetadata();
        builder.Services.AddTransient<CalculatorService>();

        _app = builder.Build();

        ((IApplicationBuilder)_app).UseServiceModel(serviceModel =>
        {
            serviceModel.AddService<CalculatorService>(serviceOptions =>
            {
                serviceOptions.DebugBehavior.IncludeExceptionDetailInFaults = true;
            });
            serviceModel.AddServiceEndpoint<CalculatorService, ICalculatorService>(
                new CoreWCF.BasicHttpBinding(), "CalculatorService");
        });

        var serviceMetadataBehavior = _app.Services.GetRequiredService<ServiceMetadataBehavior>();
        serviceMetadataBehavior.HttpGetEnabled = true;
        serviceMetadataBehavior.HttpsGetEnabled = false;

        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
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

public class CalculatorServiceIntegrationTests : IClassFixture<CoreWcfServiceFixture>
{
    private readonly CoreWcfServiceFixture _fixture;

    public CalculatorServiceIntegrationTests(CoreWcfServiceFixture fixture)
    {
        _fixture = fixture;
    }

    private ICalculatorService CreateWcfClient()
    {
        var endpointAddress = new System.ServiceModel.EndpointAddress(
            new Uri($"{_fixture.BaseUrl}/CalculatorService"));
        var binding = new System.ServiceModel.BasicHttpBinding();
        var channelFactory = new System.ServiceModel.ChannelFactory<ICalculatorService>(binding, endpointAddress);
        return channelFactory.CreateChannel();
    }

    [Fact]
    public async Task Add_ReturnsSumOfTwoNumbers()
    {
        var client = CreateWcfClient();
        try
        {
            var result = await Task.Run(() => client.Add(3.0, 4.0));
            Assert.Equal(7.0, result);
        }
        finally
        {
            ((System.ServiceModel.IClientChannel)client).Close();
        }
    }

    [Fact]
    public async Task Subtract_ReturnsDifference()
    {
        var client = CreateWcfClient();
        try
        {
            var result = await Task.Run(() => client.Subtract(10.0, 3.0));
            Assert.Equal(7.0, result);
        }
        finally
        {
            ((System.ServiceModel.IClientChannel)client).Close();
        }
    }

    [Fact]
    public async Task WsdlEndpoint_ReturnsOkWithXmlContentType()
    {
        using var http = new System.Net.Http.HttpClient();
        var response = await http.GetAsync($"{_fixture.BaseUrl}/CalculatorService?wsdl");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("text/xml", response.Content.Headers.ContentType?.MediaType ?? string.Empty);
    }
}
