using Common.Application;
using Common.Web.Tests.SliceProbes.Pack;

namespace Common.Web.Tests.SliceProbes.Ship;

public sealed class StrayHandler : ICommandHandler<PackCommand, Result>
{
    public Task<Result> HandleAsync(PackCommand command, CancellationToken ct) => Task.FromResult(Result.Success());
}
