using Keel.Metadata;

namespace Keel.Runtime.Security;

public sealed partial class EntityPermissions
{
    private readonly bool[]? _readSeries;

    /// <summary>
    /// May the caller see time series <paramref name="index"/> of <see cref="EntityDescriptor.Series"/> on readable objects? Series are
    /// members for permissions (role member rules name them): the type must be readable and the series not denied. This is the object
    /// side only — reading datapoints also needs the source telemetry (<see cref="Telemetry.SeriesAccess"/>).
    /// </summary>
    public bool CanReadSeries(int index) => (uint)index < (uint)Entity.Series.Count && CanRead && (_readSeries is null || _readSeries[index]);

    public bool CanReadSeries(TimeSeriesDescriptor series) => CanReadSeries(Entity.SeriesIndex(series));
}
