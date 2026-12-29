using Common.Application;

namespace Common.Web.Tests.SliceProbes.Pack;

public sealed class PackHandler : ICommandHandler<PackCommand, Result>
{
    public static int Weigh(int boxes) => boxes * 2;

    public Task<Result> HandleAsync(PackCommand command, CancellationToken ct) => Task.FromResult(Result.Success());
}
