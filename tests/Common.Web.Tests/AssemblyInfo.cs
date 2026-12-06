using Xunit.Sdk;
using Xunit.v3;

// Serial, because a host built through AddObservability subscribes a process-wide listener
// that starts a server Activity for another test class's request; this suite needs no container.
[assembly: Parallelization(Mode = ParallelMode.None)]
