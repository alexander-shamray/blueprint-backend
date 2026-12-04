namespace Common.Application;

/// <summary>Marks a command whose handler dispatches the commands that each open a unit of work.</summary>
/// <remarks>
/// <see cref="TransactionBehavior{TCommand,TResult}"/> opens no unit for it, so a call the handler makes between
/// two dispatches holds no transaction (§6.3).
/// </remarks>
public interface ISpansUnitsOfWork;
