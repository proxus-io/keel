using Keel.Generators.Common;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Entities;

/// <summary>
/// Emits <c>Read(IValueSource)</c> and <c>Write(IValueSink)</c>: exactly one sink call per member, in member order,
/// no boxing, no reflection.
/// </summary>
internal static class AccessorEmitter
{
    private const string Utc = "__KeelToUtc";
    private const string ParseJson = "__KeelParseJson";

    public static void Emit(SourceBuilder w, EntityModel model)
    {
        w.Line("/// <summary>Materializes an instance from a typed value source (member index = descriptor index).</summary>");
        w.Line($"public static {model.GlobalName} Read(global::Keel.Data.IValueSource source) => new {model.GlobalName}");
        w.Open();
        foreach (var m in model.Members) w.Line($"{m.Name} = {ReadExpression(m)},");
        w.Close("};");
        w.Line();

        w.Line("/// <summary>Writes every member to a typed value sink, in descriptor order.</summary>");
        w.Line("public void Write(global::Keel.Data.IValueSink sink)");
        w.Open();
        foreach (var m in model.Members) EmitWrite(w, m);
        w.Close();
        w.Line();
        EmitAssign(w, model);
        w.Line();
        w.Line("/// <summary>A new instance (parameterless constructor and property initializers).</summary>");
        w.Line($"public static {model.GlobalName} New() => new {model.GlobalName}();");

        if (!model.Calculated.IsEmpty)
        {
            w.Line();
            w.Line("/// <summary>Writes every calculated member to a typed value sink (index = calculated index).</summary>");
            w.Line("public void WriteCalculated(global::Keel.Data.IValueSink sink)");
            w.Open();
            foreach (var c in model.Calculated)
                EmitWrite(w, new MemberModel { Name = c.Name, Index = c.Index, Kind = c.Kind, TypeName = c.TypeName, IsNullable = c.IsNullable });
            w.Close();
        }

        if (model.Members.Any(m => m.Kind == ClrKind.DateTime) || model.Calculated.Any(c => c.Kind == ClrKind.DateTime))
        {
            w.Line();
            w.Line($"private static global::System.DateTimeOffset {Utc}(global::System.DateTime value) =>");
            w.Line("    value.Kind == global::System.DateTimeKind.Local");
            w.Line("        ? new global::System.DateTimeOffset(value.ToUniversalTime())");
            w.Line("        : new global::System.DateTimeOffset(global::System.DateTime.SpecifyKind(value, global::System.DateTimeKind.Utc));");
        }
        if (model.Members.Any(m => m.Kind == ClrKind.Json))
        {
            w.Line();
            w.Line($"private static global::System.Text.Json.JsonElement {ParseJson}(string json)");
            w.Open();
            w.Line("using var document = global::System.Text.Json.JsonDocument.Parse(json);");
            w.Line("return document.RootElement.Clone();");
            w.Close();
        }
    }

    /// <summary>Single-member assignment (global logic, <c>EntityValues.SetValue</c>): reads only that index from the source.</summary>
    private static void EmitAssign(SourceBuilder w, EntityModel model)
    {
        w.Line("/// <summary>Sets one member (descriptor index) from a typed value source.</summary>");
        w.Line("void global::Keel.Data.IKeelEntityObject.Assign(int member, global::Keel.Data.IValueSource source)");
        w.Open();
        w.Line("switch (member)");
        w.Open();
        foreach (var m in model.Members)
            w.Line(m.IsInitOnly
                ? $"case {Literal(m.Index)}: throw new global::System.NotSupportedException({Literal(m.Name + " is init-only.")});"
                : $"case {Literal(m.Index)}: this.{m.Name} = {ReadExpression(m)}; break;");
        w.Line("default: throw new global::System.ArgumentOutOfRangeException(nameof(member));");
        w.Close();
        w.Close();
    }

    private static string ReadExpression(MemberModel m)
    {
        var i = Literal(m.Index);
        var value = m.Kind switch
        {
            ClrKind.String => $"source.GetString({i})",
            ClrKind.Int32 => $"source.GetInt32({i})",
            ClrKind.Int64 => $"source.GetInt64({i})",
            ClrKind.Decimal => $"source.GetDecimal({i})",
            ClrKind.Double => $"source.GetDouble({i})",
            ClrKind.Boolean => $"source.GetBoolean({i})",
            ClrKind.Guid => $"source.GetGuid({i})",
            ClrKind.DateTimeOffset => $"source.GetDateTime({i})",
            ClrKind.DateTime => $"source.GetDateTime({i}).UtcDateTime",
            ClrKind.DateOnly => $"source.GetDate({i})",
            ClrKind.Enum => $"({m.TypeName})source.GetInt32({i})",
            ClrKind.Json => $"{ParseJson}(source.GetJson({i}))",
            _ => throw new ArgumentOutOfRangeException(nameof(m), m.Kind, null),
        };
        return m.IsNullable ? $"source.IsNull({i}) ? null : {value}" : value;
    }

    private static void EmitWrite(SourceBuilder w, MemberModel m)
    {
        var i = Literal(m.Index);
        var self = "this." + m.Name;
        var v = "v" + i;
        // Reference types and Nullable<T> are null-checked; a non-nullable JsonElement treats Undefined as null.
        if (m.Kind == ClrKind.Json)
        {
            var target = m.IsNullable ? $"{self} is {{ }} {v} && {v}" : $"{self} is var {v} && {v}";
            w.Line($"if ({target}.ValueKind != global::System.Text.Json.JsonValueKind.Undefined) sink.WriteJson({i}, {v}.GetRawText()); else sink.WriteNull({i});");
            return;
        }
        if (m.IsNullable || m.Kind == ClrKind.String)
        {
            w.Line($"if ({self} is {{ }} {v}) {WriteCall(m, i, v)}; else sink.WriteNull({i});");
            return;
        }
        w.Line(WriteCall(m, i, self) + ";");
    }

    private static string WriteCall(MemberModel m, string i, string value) => m.Kind switch
    {
        ClrKind.String => $"sink.WriteString({i}, {value})",
        ClrKind.Int32 => $"sink.WriteInt32({i}, {value})",
        ClrKind.Int64 => $"sink.WriteInt64({i}, {value})",
        ClrKind.Decimal => $"sink.WriteDecimal({i}, {value})",
        ClrKind.Double => $"sink.WriteDouble({i}, {value})",
        ClrKind.Boolean => $"sink.WriteBoolean({i}, {value})",
        ClrKind.Guid => $"sink.WriteGuid({i}, {value})",
        ClrKind.DateTimeOffset => $"sink.WriteDateTime({i}, {value}.ToUniversalTime())",
        ClrKind.DateTime => $"sink.WriteDateTime({i}, {Utc}({value}))",
        ClrKind.DateOnly => $"sink.WriteDate({i}, {value})",
        ClrKind.Enum => $"sink.WriteInt32({i}, (int){value})",
        _ => throw new ArgumentOutOfRangeException(nameof(m), m.Kind, null),
    };
}
