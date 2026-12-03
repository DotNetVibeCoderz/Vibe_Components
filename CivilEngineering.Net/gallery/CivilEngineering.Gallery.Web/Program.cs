using System.IO.Compression;
using CivilEngineering.Gallery.Web.Components;
using CivilEngineering.Gallery.Web.Services;
using Microsoft.AspNetCore.ResponseCompression;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<SampleRunner>();
builder.Services.AddScoped<GalleryState>();
builder.Services.AddResponseCompression(o =>
{
    // GLB models and animation frames shrink by 60–90 %.
    o.MimeTypes = [.. ResponseCompressionDefaults.MimeTypes, "model/gltf-binary", "application/geo+json"];
    o.EnableForHttps = true;
});
builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

var app = builder.Build();
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseResponseCompression();
app.UseStatusCodePagesWithReExecute("/not-found");
app.UseAntiforgery();
app.MapStaticAssets();
app.MapResultFiles();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
