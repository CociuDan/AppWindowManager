using AppWindowManager.Shared;
using AppWindowManager.Updater.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// Empty: the updater reads no settings files, environment or command line through the host, and keeps its own log, so
// the default builder's configuration, file watchers and logging would only take memory.
var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { Args = args });
builder.Services.AddWindowsService(options => options.ServiceName = InstallLayout.ServiceName);
builder.Services.AddHostedService<UpdateWorker>();
builder.Build().Run();
