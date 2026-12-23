namespace WindPark.UI.Helpers;

/// <summary>
/// Canonical navigation request emitted by equipment detail dialogs (TurbineDetailWindow and future
/// BESS, Substation, Feeder, or Weather Station detail dialogs) to switch to WP-TAB-SENSORS with
/// filters applied specifically for that equipment unit and component/subsystem item.
/// </summary>
public sealed record SensorFilterNavigationRequest(
    string HostEntityId,
    string? ComponentKey = null,
    string? Category = null,
    string? SearchText = null,
    string? ControllerModuleId = null);
