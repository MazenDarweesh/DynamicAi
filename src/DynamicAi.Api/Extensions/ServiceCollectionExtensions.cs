using DynamicAi.Api.Security;
using DynamicAi.Application.Interfaces;
using DynamicAi.Application.Models;
using DynamicAi.Application.Prompts;
using DynamicAi.Application.Services;
using DynamicAi.Application.Services.Analytics;
using DynamicAi.Application.Services.Handlers;
using DynamicAi.Application.Services.LLM;
using DynamicAi.Application.Services.SqlEngine;
using DynamicAi.Infrastructure.Persistence;
using DynamicAi.Infrastructure.Repositories;
using DynamicAi.Infrastructure.Services;
using Google.GenAI;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;

namespace DynamicAi.Api.Extensions;

/// <summary>
/// Centralizes DI service registrations for Application, Infrastructure, and API layers.
/// </summary>
public static class ServiceCollectionExtensions
{
    public const string CorsPolicyName = "DynamicAiCors";
    public static IServiceCollection AddDynamicAiServices(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddApplicationServices()
            .AddInfrastructureServices(configuration)
            .AddApiPresentation(configuration);

        return services;
    }

    private static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        // Orchestration & Directed Page Query Pipeline
        services.AddTransient<IQueryOrchestrator, QueryOrchestrator>();
        services.AddTransient<IUnifiedQueryHandler, UnifiedQueryHandler>();
        services.AddTransient<IPredictionService, PredictionService>();

        // Single-Pass SQL Guard, Validation, Rewriting & Execution
        services.AddSingleton<IQueryIrCompiler, QueryIrCompiler>();
        services.AddTransient<ISqlGuardPipeline, SqlGuardPipeline>();
        services.AddTransient<ISqlExecutionPipeline, SqlExecutionPipeline>();
        services.AddTransient<ISqlSanitizerService, SqlSanitizerService>();
        services.AddTransient<ISqlValidatorService, SqlValidatorService>();
        services.AddTransient<ISqlRewriterService, SqlRewriterService>();

        // Prompt Template Engine
        services.AddSingleton<IPromptTemplateEngine, PromptTemplateEngine>();

        // Analytics, Feedback, Diagnostics & Budget
        services.AddSingleton<IPredictionMathService, PredictionMathService>();
        services.AddScoped<IFeedbackService, FeedbackService>();
        services.AddScoped<IMetricsService, MetricsService>();
        services.AddTransient<IDailyBudgetLimitService, DailyBudgetLimitService>();
        services.AddSingleton<IFailedQueryLogger, FailedQueryLogger>();

        return services;
    }

    private static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Persistence
        var appDbConnectionString = configuration.GetConnectionString("AppDbContextConnection");
        services.AddDbContext<AppDbContext>(options => options.UseSqlServer(appDbConnectionString));

        // Repositories
        services.AddScoped<ITrainingExampleRepository, TrainingExampleRepository>();
        services.AddScoped<IQueryLogRepository, QueryLogRepository>();
        services.AddScoped<ILlmUsageLogRepository, LlmUsageLogRepository>();
        services.AddScoped<IConversationContextService, ConversationContextService>();
        services.AddScoped<IColumnSynonymRepository, ColumnSynonymRepository>();

        // Core Infrastructure Services
        services.AddMemoryCache();
        services.AddSingleton<IDbSchemaProvider, DbSchemaProvider>();
        services.AddTransient<ISandboxedSqlExecutor, SandboxedSqlExecutor>();
        services.AddSingleton<IQueryCacheService, ExactQueryCacheService>();
        services.AddSingleton<ITokenCounter, GeminiTokenCounter>();

        services.Configure<IntegrationSecurityOptions>(configuration.GetSection(IntegrationSecurityOptions.Section));
        services.AddSingleton<ITenantConnectionResolver, TenantConnectionResolver>();

        services.Configure<LlmProviderPricingConfig>(configuration.GetSection("LlmProviderPricing"));
        services.AddSingleton<ILlmUsageTracker, LlmUsageTracker>();

        // Gemini LLM Clients
        services.AddGeminiClients(configuration);

        return services;
    }

    private static IServiceCollection AddGeminiClients(this IServiceCollection services, IConfiguration configuration)
    {
        var googleApiKey = configuration["Gemini:ApiKey"];

        services.AddSingleton(_ => new Client(
            apiKey: string.IsNullOrWhiteSpace(googleApiKey) ? null : googleApiKey));

        services.AddSingleton<ILlmClient, GoogleGenAiClient>();

        return services;
    }

    private static IServiceCollection AddApiPresentation(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.Section));

        services
            .AddAuthentication(ApiKeyAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
                ApiKeyAuthenticationHandler.SchemeName,
                _ => { });

        services.AddAuthorization(options =>
        {
            options.AddPolicy(
                ApiKeyAuthenticationHandler.AdminPolicyName,
                policy => policy.RequireRole("Admin"));
        });

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            if (configuration.GetValue<bool>("Hosting:TrustForwardedHeaders", false))
            {
                options.KnownNetworks.Clear();
                options.KnownProxies.Clear();
            }
        });

        services.AddControllers();
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();

        var configuredOrigins = configuration.GetSection("Cors:AllowedOrigins")
            .Get<string[]>()?
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Select(o => o.Trim())
            .ToArray();
        var allowedOrigins = configuredOrigins is { Length: > 0 }
            ? configuredOrigins
            : ["http://localhost:4200", "http://localhost:8080"];

        services.AddCors(options =>
        {
            options.AddPolicy(CorsPolicyName, policy =>
            {
                policy.WithOrigins(allowedOrigins)
                    .AllowAnyMethod()
                    .AllowAnyHeader();
            });
        });

        return services;
    }
}
