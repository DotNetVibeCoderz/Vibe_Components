using OilGas.FieldApp.Services;

namespace OilGas.FieldApp;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().ConfigureFonts(fonts =>
        {
            fonts.AddFont("BarlowCondensed-SemiBold.ttf", Hmi.Display);
            fonts.AddFont("IBMPlexSans-Regular.ttf", Hmi.Body);
            fonts.AddFont("IBMPlexSans-SemiBold.ttf", Hmi.BodyBold);
            fonts.AddFont("IBMPlexMono-Regular.ttf", Hmi.Mono);
            fonts.AddFont("IBMPlexMono-SemiBold.ttf", Hmi.MonoBold);
        });
        builder.Services.AddSingleton<FieldService>();
        builder.Services.AddSingleton<RoundsStore>();
        return builder.Build();
    }
}
