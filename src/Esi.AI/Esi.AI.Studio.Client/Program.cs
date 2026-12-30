using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.FluentUI.AspNetCore.Components;
using Elsa.Studio.Workflows.Designer.Extensions;
using Esi.AI.Workflow;
using Esi.AI.Studio.Contracts;
using Esi.AI.Studio.Client.Services;
using Esi.AI.Module.Avatar;
using Microsoft.Extensions.Localization;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.RegisterCustomElsaStudioElements();

builder.Services.AddScoped(sp => new HttpClient
{
	BaseAddress = new Uri(builder.HostEnvironment.BaseAddress)
});
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthenticationStateDeserialization();
builder.Services.AddFluentUIComponents();
builder.Services.AddEsiAiWorkflowDesigner();
builder.Services.AddScoped<IClientStateStore, ClientStateStore>();
builder.Services.AddScoped<SignalRDataService>();
builder.Services.AddScoped<IDataService>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IAudioChatClientService>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IAvatarStudioClient>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddSingleton<IStringLocalizer<AvatarResources>, AvatarStringLocalizer>();
builder.Services.AddScoped<IModelDownloadEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IModelRuntimeEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IBackendRequirementEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IApplicationSettingsEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IProviderTraceEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IInferenceLogEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<ICopilotSessionEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IVulkanLogEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<ITrainingRunEvents>(services => services.GetRequiredService<SignalRDataService>());
builder.Services.AddScoped<IBenchmarkRunEvents>(services => services.GetRequiredService<SignalRDataService>());

await builder.Build().RunAsync();
