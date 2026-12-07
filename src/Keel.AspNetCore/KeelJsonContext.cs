using System.Text.Json;
using System.Text.Json.Serialization;

namespace Keel.AspNetCore;

/// <summary>Response of <c>POST /api/telemetry/{entityId}</c>: the number of ingested rows.</summary>
public sealed record IngestResult(int Rows);

/// <summary>Response of <c>GET /health</c>.</summary>
public sealed record HealthStatus(string Status);

/// <summary>
/// System.Text.Json source-generated metadata for Keel's fixed-shape payloads (no reflection-based serialization).
/// Model-driven payloads (rows, criteria, bodies, /api/meta) are read/written with Utf8JsonReader/Utf8JsonWriter directly.
/// Registered first in the HTTP JSON options' resolver chain by AddKeel.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(IngestResult))]
[JsonSerializable(typeof(HealthStatus))]
public sealed partial class KeelJsonContext : JsonSerializerContext;
