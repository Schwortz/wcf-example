using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using WcfServiceLib;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddServiceModelServices();
builder.Services.AddServiceModelMetadata();
builder.Services.AddTransient<CalculatorService>();

var app = builder.Build();

app.UseServiceModel(serviceModel =>
{
    serviceModel.AddService<CalculatorService>(serviceOptions =>
    {
        serviceOptions.DebugBehavior.IncludeExceptionDetailInFaults = true;
    });
    serviceModel.AddServiceEndpoint<CalculatorService, ICalculatorService>(
        new BasicHttpBinding(), "CalculatorService");
});

var serviceMetadataBehavior = app.Services.GetRequiredService<ServiceMetadataBehavior>();
serviceMetadataBehavior.HttpGetEnabled = true;
serviceMetadataBehavior.HttpsGetEnabled = false;

app.Logger.LogInformation("The service is ready at http://localhost:8080/CalculatorService");
app.Logger.LogInformation("WSDL is available at http://localhost:8080/CalculatorService?wsdl");

await app.RunAsync();

public partial class Program { }
