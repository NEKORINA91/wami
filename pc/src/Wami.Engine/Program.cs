using Wami.Engine;

// Admin-only recovery: forgot the owner PIN?
//   Stop the WAMI service, then run (as administrator):  WamiEngine.exe --reset-pin
// Only an administrator can do this, because the data folder is locked to admins.
if (args.Contains("--reset-pin"))
{
    using var store = new Store();
    store.Set("ownerPin", null);
    Console.WriteLine("Owner PIN removed. Start the WAMI service and open WAMI to set a new one.");
    return;
}

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(o => o.ServiceName = "WAMI");

// Log only to our own small file (no Windows Event Log entries = nothing left after uninstall).
Paths.EnsureDataDir();
builder.Logging.ClearProviders();
builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(Paths.DataDir, "wami.log")));
if (!Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
    builder.Logging.AddSimpleConsole(); // running by hand for testing

builder.Services.AddSingleton<Store>();
builder.Services.AddSingleton<OwnerAuth>();
builder.Services.AddSingleton<ProcessNames>();
builder.Services.AddSingleton<TrafficMonitor>();
builder.Services.AddSingleton<Prober>();
builder.Services.AddSingleton<ModeController>();
builder.Services.AddSingleton<EngineState>();
builder.Services.AddSingleton<CommandHandler>();
builder.Services.AddHostedService<Engine>();
builder.Services.AddHostedService<PipeServer>();

builder.Build().Run();
