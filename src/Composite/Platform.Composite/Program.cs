using System.Runtime.InteropServices;
using Common.Web;
using Platform.Composite;

if (args is [HealthProbe.Argument]) Environment.Exit(await CompositeHost.ProbeAsync());   // §14.1's healthcheck

using CancellationTokenSource shutdown = new();

// The process's one listener, where a host on its own has the console lifetime's: ADR-226's stop is a
// requested one only when it began here.
using PosixSignalRegistration interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
using PosixSignalRegistration quit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, Stop);
using PosixSignalRegistration terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);

await using CompositeHost composite = CompositeHost.Build(CompositeHost.Configuration(args), args);

return await composite.RunAsync(shutdown.Token);

void Stop(PosixSignalContext context)
{
    context.Cancel = true;
    shutdown.Cancel();
}
