namespace Keel.Metadata;

/// <summary>Storage-neutral data types. Mapping (generator/runtime):
/// String→text/String, Int32→integer/Int32, Int64→bigint/Int64, Decimal→numeric(p,s)/Decimal(p,s),
/// Double→double precision/Float64, Boolean→boolean/Bool, Guid→uuid/UUID,
/// DateTime→timestamptz/DateTime64(3,'UTC') (CLR DateTimeOffset or UTC DateTime), Date→date/Date32 (DateOnly),
/// Enum→integer/Int32 (names in <see cref="MemberDescriptor.EnumValues"/>), Json→jsonb/JSON (CLR string or JsonElement).</summary>
public enum DataType : byte
{
    String,
    Int32,
    Int64,
    Decimal,
    Double,
    Boolean,
    Guid,
    DateTime,
    Date,
    Enum,
    Json,
}

public enum EntityKind : byte
{
    /// <summary>Mutable business entity in PostgreSQL.</summary>
    Entity,
    /// <summary>Append-only telemetry in ClickHouse.</summary>
    Telemetry,
    /// <summary>Non-persistent parameters of popup actions (<see cref="ParametersObjectAttribute"/>); never stored or queried.</summary>
    Parameters,
}

public sealed partial record EnumValue(string Name, long Value, string Caption);
