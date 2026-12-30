using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Elsa.Studio.Workflows.Designer.Extensions;
using System.Net.Http.Headers;
using Esi.AI.Studio.Components;
using Esi.AI.Studio.Components.Account;
using Esi.AI.Studio.Authentication;
using Esi.AI.Studio.Data;
using Esi.AI.Studio.Hubs;
using Esi.AI.Studio.Services;
using Esi.AI.Studio.Services.Avatar;
using Esi.AI.Studio.Client.Services;
using Esi.AI.Studio.Contracts;
using Esi.AI.Core.ModelLoading;
using Esi.AI.Models;
using Esi.AI.PyTorch;
using Esi.AI.Module.Copilot;
using Esi.AI.Module.Avatar;
using Esi.AI.Workflow;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using ModelContextProtocol.AspNetCore;

using var singleInstanceMutex = new Mutex(false, "Esi.AI.Studio");
try
{
    if (!singleInstanceMutex.WaitOne(TimeSpan.Zero))
    {
        Console.Error.WriteLine("Esi.AI Studio is already running.");
        return;
    }
}
catch (AbandonedMutexException)
{
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.WebHost.UseStaticWebAssets();

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization();
builder.Services.AddFluentUIComponents();
builder.Services.AddEsiAiWorkflowDesigner();
builder.Services.AddEsiAiBackendModules();
builder.Services.AddScoped<IClientStateStore, ClientStateStore>();
builder.Services.AddControllers();
builder.Services.AddSignalR(options =>
{
    options.MaximumParallelInvocationsPerClient = 8;
    options.MaximumReceiveMessageSize = 8 * 1024 * 1024;
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
});
var avatarOrigins = builder.Configuration
    .GetSection($"{AvatarAgentOptions.SectionName}:AllowedOrigins")
    .Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy("AvatarClient", policy =>
    {
        if (avatarOrigins.Length > 0)
        {
            policy
                .WithOrigins(avatarOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();
        }
    });
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddOpenApi();
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<AppointmentHubOptions>(
    builder.Configuration.GetSection(AppointmentHubOptions.SectionName));
builder.Services.Configure<AvatarAgentOptions>(
    builder.Configuration.GetSection(AvatarAgentOptions.SectionName));
builder.Services.AddSingleton<AvatarMcpAccessKey>();
builder.Services.AddSingleton<AvatarMcpToolGuard>();
builder.Services.AddMcpServer()
    .WithHttpTransport(options =>
    {
        options.SessionMode = HttpServerSessionMode.Stateless;
    })
    .WithTools<AppointmentConfirmMcpTools>();
builder.Services.AddScoped<HttpClient>(serviceProvider =>
{
    var request = serviceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext?.Request
        ?? throw new InvalidOperationException("No active HTTP request is available.");
    return new HttpClient
    {
        BaseAddress = new Uri($"{request.Scheme}://{request.Host}/")
    };
});

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies(options =>
    {
        options.ApplicationCookie?.Configure(cookieOptions =>
        {
            cookieOptions.Events.OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                }

                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
            cookieOptions.Events.OnRedirectToAccessDenied = context =>
            {
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                }

                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
        });
builder.Services.AddAuthentication()
        .AddScheme<AuthenticationSchemeOptions, AvatarDeviceAuthenticationHandler>(
            AvatarDeviceAuthenticationHandler.SchemeName,
            _ => { });

builder.Services.AddAuthorizationBuilder()
        .AddPolicy("AvatarClient", policy =>
        {
            policy.AddAuthenticationSchemes(
                IdentityConstants.ApplicationScheme,
                AvatarDeviceAuthenticationHandler.SchemeName);
            policy.RequireAuthenticatedUser();
        });
    });

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();
builder.Services.AddSingleton<OpenVinoLoadGate>();
builder.Services.AddSingleton<OpenVinoDiagnosticsService>();
builder.Services.AddSingleton<OpenVinoDriverInstaller>();
builder.Services.Configure<BackendSandboxOptions>(builder.Configuration.GetSection("BackendSandbox"));
builder.Services.AddSingleton<BackendSandboxBroker>();
builder.Services.AddHostedService<BackendSandboxBroker>(services => services.GetRequiredService<BackendSandboxBroker>());
builder.Services.AddSingleton<IBackendDiagnosticsService, BackendDiagnosticsService>();
builder.Services.AddSingleton<BackendPrerequisiteProvisioner>();
builder.Services.AddSingleton<BackendRequirementMonitor>();
builder.Services.AddHostedService(services => services.GetRequiredService<BackendRequirementMonitor>());
builder.Services.AddSingleton<IBackendRequirementState>(services => services.GetRequiredService<BackendRequirementMonitor>());
builder.Services.AddSingleton<IModelRuntimeStatusPublisher, SignalRModelRuntimeStatusPublisher>();
builder.Services.AddSingleton<VulkanLogStore>();
builder.Services.AddSingleton<IVulkanLogStatusPublisher, SignalRVulkanLogStatusPublisher>();
builder.Services.Configure<PyTorchTrainingOptions>(builder.Configuration.GetSection("PyTorchTraining"));
builder.Services.AddSingleton(services => services.GetRequiredService<IOptions<PyTorchTrainingOptions>>().Value);
builder.Services.AddSingleton<IPythonTrainingProcessRunner, PythonTrainingProcessRunner>();
builder.Services.AddSingleton<ITrainingRunStatusPublisher, SignalRTrainingRunStatusPublisher>();
builder.Services.AddSingleton<IPyTorchTrainingService, PyTorchTrainingService>();
builder.Services.AddSingleton<ModelRuntime>(services =>
    new ModelRuntime(
        services.GetRequiredService<Esi.AI.Backend.Abstractions.IBackendRuntimeResolver>(),
        services.GetRequiredService<IModelRuntimeStatusPublisher>(),
        new ModelLifecycleCoordinator(),
        services.GetRequiredService<ILogger<ModelRuntime>>()));
builder.Services.AddSingleton<IModelRuntimeShutdown>(services => services.GetRequiredService<ModelRuntime>());
builder.Services.AddHostedService(services => services.GetRequiredService<ModelRuntime>());
builder.Services.AddSingleton<IInferenceFailureCoordinator, InferenceFailureCoordinator>();
builder.Services.Configure<AudioChatOptions>(builder.Configuration.GetSection(AudioChatOptions.SectionName));
builder.Services.AddScoped<IAudioChatClientService, ServerAudioChatClientService>();
builder.Services.AddScoped<IAvatarStudioClient>(
    services => (IAvatarStudioClient)services.GetRequiredService<IAudioChatClientService>());
builder.Services.AddSingleton<IAudioTranscriber>(services =>
    new WhisperCppTranscriber(
        services.GetRequiredService<IOptions<AudioChatOptions>>(),
        services.GetRequiredService<IHostEnvironment>(),
        services.GetRequiredService<ILogger<WhisperCppTranscriber>>()));
builder.Services.AddSingleton<IAudioVisemeAnalyzer>(services =>
    new RhubarbLipSyncVisemeAnalyzer(
        services.GetRequiredService<IOptions<AudioChatOptions>>(),
        services.GetRequiredService<IHostEnvironment>(),
        services.GetRequiredService<ILogger<RhubarbLipSyncVisemeAnalyzer>>()));
builder.Services.AddSingleton<SupertonicTtsSynthesizer>(services =>
    new SupertonicTtsSynthesizer(
        services.GetRequiredService<IOptions<AudioChatOptions>>(),
        services.GetRequiredService<IHostEnvironment>(),
        services.GetRequiredService<IAudioVisemeAnalyzer>(),
        services.GetRequiredService<ILogger<SupertonicTtsSynthesizer>>()));
builder.Services.AddSingleton<IAudioSpeechSynthesizer>(
    services => services.GetRequiredService<SupertonicTtsSynthesizer>());
builder.Services.AddScoped<IAvatarStudioSessionService, AvatarStudioSessionService>();
builder.Services.AddScoped<IAvatarAgentRuntime, AgentFrameworkAvatarRuntime>();
builder.Services.AddSingleton<AppointmentHubClient>();
builder.Services.AddSingleton<IAppointmentHubClient>(
    services => services.GetRequiredService<AppointmentHubClient>());
builder.Services.AddHostedService(
    services => services.GetRequiredService<AppointmentHubClient>());
builder.Services.AddHostedService(
    services => services.GetRequiredService<SupertonicTtsSynthesizer>());
builder.Services.AddSingleton<AudioChatService>(services =>
    new AudioChatService(
        services.GetRequiredService<IOptions<AudioChatOptions>>(),
        services.GetRequiredService<IAudioTranscriber>(),
        services.GetRequiredService<IAudioSpeechSynthesizer>(),
        services.GetRequiredService<IServiceScopeFactory>(),
        services.GetRequiredService<IHubContext<DataHub>>(),
        services.GetRequiredService<IHubContext<AvatarHub>>(),
        services.GetRequiredService<ILogger<AudioChatService>>()));
builder.Services.AddSingleton<IAudioChatService>(
    services => services.GetRequiredService<AudioChatService>());
builder.Services.AddSingleton<ApplicationSettingsService>();
builder.Services.AddSingleton<InferenceTimeoutPolicy>();
builder.Services.AddSingleton<OptimajetFlowRuntime>();
builder.Services.AddSingleton<IOptimajetFlowRuntime>(services => services.GetRequiredService<OptimajetFlowRuntime>());
builder.Services.AddHostedService(services => services.GetRequiredService<OptimajetFlowRuntime>());
builder.Services.AddScoped<IModelDownloadEvents, ServerModelDownloadEvents>();
builder.Services.AddScoped<IModelRuntimeEvents, ServerModelDownloadEvents>();
builder.Services.AddScoped<IBackendRequirementEvents, ServerModelDownloadEvents>();
builder.Services.AddScoped<IApplicationSettingsEvents, ServerModelDownloadEvents>();
builder.Services.AddScoped<IVulkanLogEvents, ServerModelDownloadEvents>();
builder.Services.AddScoped<ITrainingRunEvents, ServerModelDownloadEvents>();
builder.Services.AddScoped<IBenchmarkRunEvents, ServerModelDownloadEvents>();
builder.Services.AddSingleton<ProviderTraceStore>();
builder.Services.AddScoped<IProviderTraceEvents, ServerProviderTraceEvents>();
builder.Services.AddSingleton<IBenchmarkRunPublisher, SignalRBenchmarkRunPublisher>();
builder.Services.AddSingleton<IInferenceLogPublisher, SignalRInferenceLogPublisher>();
builder.Services.AddSingleton<InferenceLogService>();
builder.Services.AddScoped<IInferenceLogEvents, ServerInferenceLogEvents>();
builder.Services.AddSingleton<CopilotSessionService>();
builder.Services.AddSingleton<ICopilotSessionPublisher, SignalRCopilotSessionPublisher>();
builder.Services.AddSingleton<ICopilotSessionService>(services => services.GetRequiredService<CopilotSessionService>());
builder.Services.AddSingleton<ICopilotSessionEvents>(services => services.GetRequiredService<CopilotSessionService>());
builder.Services.AddAvatarModule(builder.Configuration);
builder.Services.AddHttpClient("HuggingFace", client =>
{
    client.BaseAddress = new Uri("https://huggingface.co/");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Esi.AI.Studio/1.0");
    var token = builder.Configuration["ModelLibrary:HuggingFaceToken"] ?? Environment.GetEnvironmentVariable("HF_TOKEN");
    if (!string.IsNullOrWhiteSpace(token))
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
});
builder.Services.AddSingleton<ILocalModelScanner, LocalModelScanner>();
builder.Services.AddSingleton<ModelLibraryService>(services =>
    new ModelLibraryService(
        services.GetRequiredService<IHttpClientFactory>().CreateClient("HuggingFace"),
        services.GetRequiredService<IHubContext<DataHub>>(),
        services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(),
        localModelScanner: services.GetRequiredService<ILocalModelScanner>()));
builder.Services.AddSingleton<ILocalModelCatalog>(services => services.GetRequiredService<ModelLibraryService>());
builder.Services.AddSingleton<IModelDirectoryCatalog>(services => services.GetRequiredService<ModelLibraryService>());
builder.Services.AddSingleton<IHuggingFaceCatalog>(services => services.GetRequiredService<ModelLibraryService>());
builder.Services.AddSingleton<IModelDownloadManager>(services => services.GetRequiredService<ModelLibraryService>());
builder.Services.AddScoped<IInferenceScheduler, InferenceScheduler>();
builder.Services.AddSingleton<OpenAiBackendBridgeServer>();
builder.Services.AddHostedService(services => services.GetRequiredService<OpenAiBackendBridgeServer>());
builder.Services.AddScoped<ISemanticKernelChatService, SemanticKernelChatService>();
builder.Services.AddScoped<OpenAiCompatibleBackendMiddleware>();
builder.Services.AddScoped<IInferenceService, InferenceService>();
builder.Services.AddSingleton<ModelConfigurationLoadCoordinator>();
builder.Services.AddScoped<DataService>();
builder.Services.AddScoped<ModelConfigurationSeeder>();
builder.Services.AddScoped<ModelMetadataSeeder>();
    builder.Services.AddScoped<IDataService>(services => services.GetRequiredService<DataService>());

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    db.Database.Migrate();
    await scope.ServiceProvider.GetRequiredService<InferenceLogService>().InferenceLog_MarkInterruptedAsync();
    await scope.ServiceProvider.GetRequiredService<ApplicationSettingsService>().SeedAsync();
    await scope.ServiceProvider.GetRequiredService<ModelConfigurationSeeder>().SeedAsync();
    await scope.ServiceProvider.GetRequiredService<ModelMetadataSeeder>().SeedAsync();

    var library = scope.ServiceProvider.GetRequiredService<ModelLibraryService>();
    await library.RestoreDownloadsAsync();
    var dataService = scope.ServiceProvider.GetRequiredService<DataService>();
    await dataService.Model_UpdateAsync();
    await dataService.FlowDefinition_SeedDefaultsAsync();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();

    app.UseHttpsRedirection();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAuthentication();
app.UseAuthorization();
app.UseCors("AvatarClient");
app.UseAntiforgery();

app.MapOpenApi();
app.UseSwagger();
app.UseSwaggerUI();
app.MapControllers();
app.MapStaticAssets();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(
        typeof(Esi.AI.Studio.Client._Imports).Assembly,
        typeof(Esi.AI.Module.Copilot.Copilot).Assembly,
        typeof(Esi.AI.Module.Avatar.AvatarModuleMarker).Assembly);
var avatarMcpEndpoint = app.MapMcp("/mcp/avatar");
avatarMcpEndpoint.AddEndpointFilter(async (context, next) =>
{
    var httpContext = context.HttpContext;
    var remoteAddress = httpContext.Connection.RemoteIpAddress;
    var accessKey = httpContext.RequestServices
        .GetRequiredService<AvatarMcpAccessKey>().Value;
    if (remoteAddress is null
        || !System.Net.IPAddress.IsLoopback(remoteAddress)
        || !string.Equals(
            httpContext.Request.Headers["X-Esi-Avatar-Mcp-Key"].ToString(),
            accessKey,
            StringComparison.Ordinal))
    {
        return Results.NotFound();
    }

    return await next(context);
});
app.MapHub<DataHub>("/hubs/data");
app.MapHub<AvatarHub>("/hubs/avatar")
    .RequireCors("AvatarClient");

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();

var applicationLifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
applicationLifetime.ApplicationStarted.Register(() =>
{
    var addresses = app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()?.Addresses ?? app.Urls;
    var urls = string.Join(" ; ", addresses);
    Console.WriteLine($"Now ready on: {urls}");
});

app.Run();
