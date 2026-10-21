using LeetCoach.Infrastructure;
using LeetCoach.Web.Components;
using LeetCoach.Web.Services;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options => options.DetailedErrors = builder.Environment.IsDevelopment());
builder.Services.AddMudServices(options =>
{
    // Bottom-left keeps messages clear of the workspace toolbar's Run and Submit buttons.
    options.SnackbarConfiguration.PositionClass = MudBlazor.Defaults.Classes.Position.BottomLeft;
    options.SnackbarConfiguration.VisibleStateDuration = 4000;
});
builder.Services.AddLeetCoach(builder.Configuration);
builder.Services.AddSingleton<MarkdownRenderer>();
builder.Services.AddScoped<ThemeState>();
builder.Services.AddScoped<GenerationLauncher>();

var app = builder.Build();

await LeetCoachStartup.InitializeAsync(app.Services, app.Lifetime.ApplicationStopping);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync();
