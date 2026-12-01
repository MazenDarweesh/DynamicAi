using DynamicAi.Api.Extensions;
using DynamicAi.Api.Middleware;
using Serilog;

Console.OutputEncoding = System.Text.Encoding.UTF8;

var configuration = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json")
    .AddJsonFile($"appsettings.{Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production"}.json", true)
    .Build();

Log.Logger = new LoggerConfiguration()
    .ConfigureDynamicAiSerilog(configuration)
    .CreateLogger();

try
{
    Log.Information("Starting web application");

    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, serilogConfig) =>
        serilogConfig.ConfigureDynamicAiSerilog(context.Configuration, services));

    builder.Services.AddDynamicAiServices(builder.Configuration);
    builder.Services.AddDynamicAiObservability(builder.Configuration);

    var app = builder.Build();

    if (builder.Configuration.GetValue<bool>("Hosting:TrustForwardedHeaders", false))
    {
        app.UseForwardedHeaders();
    }

    var pathBase = builder.Configuration["Hosting:PathBase"]?.Trim();
    if (!string.IsNullOrWhiteSpace(pathBase))
    {
        app.UsePathBase(pathBase.StartsWith('/') ? pathBase : "/" + pathBase);
    }

    app.UseMiddleware<CorrelationIdMiddleware>();
    app.UseSerilogRequestLogging();
    app.UseMiddleware<ExceptionHandlingMiddleware>();
    app.UseMiddleware<RequestMetricsMiddleware>();

    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    if (!app.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Hosting:EnableHttpsRedirection", false))
    {
        app.UseHttpsRedirection();
    }

    if (!string.IsNullOrWhiteSpace(app.Environment.WebRootPath) && Directory.Exists(app.Environment.WebRootPath))
    {
        app.UseDefaultFiles();
        app.UseStaticFiles();
    }

    app.UseCors(ServiceCollectionExtensions.CorsPolicyName);
    app.UseAuthentication();
    app.UseAuthorization();
    app.UseMiddleware<LlmBudgetLimitMiddleware>();
    app.MapControllers();

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
