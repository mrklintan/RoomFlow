using System.Collections.Immutable;
using RoomFlow.Core;

namespace RoomFlow.App;

public sealed class MainWindowViewModel(ISessionCoordinator coordinator)
{
    public string Status => "Ljudmotorn är inte tillgänglig";
    public string Detail => "Detta är RoomFlows första appgrund. Sökning efter mottagare och uppspelning är ännu inte implementerade.";
    public ImmutableArray<LogicalReceiver> Receivers { get; } = [];
    public bool CanStart => false;
    public bool CanStop => false;
    public Task CloseAsync() => coordinator.CloseAsync();
}
