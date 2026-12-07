using Keel.Generators.Common;
using static Keel.Generators.Common.Naming;

namespace Keel.Generators.Modules;

/// <summary>Emits the manifest's ParametersObjects, Logic and Actions (with a compile-time dispatch per action).</summary>
internal static class ActionEmitter
{
    private const string List = "global::System.Collections.Generic.IReadOnlyList";
    private const string Md = "global::Keel.Metadata.";

    public static void EmitLogic(SourceBuilder w, ManifestModel model)
    {
        if (!model.ParametersObjects.IsEmpty)
        {
            w.Line();
            w.Line($"public override {List}<{Md}EntityDescriptor> ParametersObjects {{ get; }} =");
            w.Open("[");
            foreach (var p in model.ParametersObjects) w.Line($"global::{p}.Descriptor,");
            w.Close("];");
        }
        if (!model.Logic.IsEmpty)
        {
            w.Line();
            w.Line($"public override {List}<global::Keel.Logic.IEntityLogic> Logic {{ get; }} =");
            w.Open("[");
            foreach (var l in model.Logic)
                w.Line(l.Target is null ? $"new {l.TypeName}()," : $"new global::Keel.Logic.BoundLogic(new {l.TypeName}(), {Literal(l.EntityId)}),");
            w.Close("];");
        }
        if (!model.GlobalLogic.IsEmpty)
        {
            w.Line();
            w.Line($"public override {List}<global::Keel.Logic.GlobalLogic> GlobalLogic {{ get; }} =");
            w.Open("[");
            foreach (var g in model.GlobalLogic) w.Line($"new {g}(),");
            w.Close("];");
        }
        var views = model.Views.Where(v => v.EntityId != LogicDiscovery.DashboardMarker).ToList();
        if (views.Count > 0)
        {
            w.Line();
            w.Line($"public override {List}<global::Keel.Views.IEntityViews> Views {{ get; }} =");
            w.Open("[");
            foreach (var v in views) w.Line($"new {v.TypeName}(),");
            w.Close("];");
        }
        var dashboards = model.Views.Where(v => v.EntityId == LogicDiscovery.DashboardMarker).ToList();
        if (dashboards.Count > 0)
        {
            w.Line();
            w.Line($"public override {List}<global::Keel.Views.Dashboard> Dashboards {{ get; }} =");
            w.Open("[");
            foreach (var d in dashboards) w.Line($"new {d.TypeName}(),");
            w.Close("];");
        }
        if (!model.StateMachines.IsEmpty)
        {
            w.Line();
            w.Line($"public override {List}<global::Keel.Logic.IEntityStateMachine> StateMachines {{ get; }} =");
            w.Open("[");
            foreach (var m in model.StateMachines) w.Line($"new {m.TypeName}(),");
            w.Close("];");
        }
        if (!model.Actions.IsEmpty)
        {
            w.Line();
            w.Line($"public override {List}<{Md}ActionDescriptor> Actions {{ get; }} =");
            w.Open("[");
            foreach (var a in model.Actions) EmitAction(w, a);
            w.Close("];");
        }
        if (!model.AppActions.IsEmpty)
        {
            w.Line();
            w.Line($"public override {List}<{Md}ActionDescriptor> AppActions {{ get; }} =");
            w.Open("[");
            foreach (var a in model.AppActions) EmitAction(w, a);
            w.Close("];");
        }
    }

    private static void EmitAction(SourceBuilder w, ActionModel a)
    {
        w.Line($"new {Md}ActionDescriptor");
        w.Open();
        w.Line($"Id = {Literal(a.Id)},");
        w.Line($"EntityId = {Literal(a.EntityId)},");
        w.Line($"Name = {Literal(a.Name)},");
        w.Line($"Caption = {Literal(a.Caption)},");
        w.Line($"Selection = global::Keel.Selection.{SelectionName(a.Selection)},");
        w.Line($"Kind = {Md}ActionKind.{KindName(a.Kind)},");
        if (a.TargetCriteria is not null) w.Line($"TargetCriteria = {Literal(a.TargetCriteria)},");
        if (a.Confirmation is not null) w.Line($"Confirmation = {Literal(a.Confirmation)},");
        if (a.Category is not null) w.Line($"Category = {Literal(a.Category)},");
        if (a.Icon is not null) w.Line($"Icon = {Literal(a.Icon)},");
        w.Line($"RequiredOperation = global::Keel.Security.Operations.{(a.RequiredOperation == 1 ? "Read" : "Write")},");
        if (a.Order != 0) w.Line($"Order = {Literal(a.Order)},");
        if (a.Group is not null) w.Line($"Group = {Literal(a.Group)},");
        if (a.Target is not null) w.Line($"DeclaredFor = {Literal(a.Target)},");
        if (a.ParameterKind == ActionParameterKind.Parameters) w.Line($"Parameters = {a.ParameterType}.Descriptor,");
        if (!a.Choices.IsEmpty)
        {
            w.Line("Choices =");
            w.Open("[");
            foreach (var c in a.Choices) w.Line($"new {Md}ActionChoice({Literal(c.Value)}, {Literal(c.Caption)}),");
            w.Close("],");
        }
        if (a.ChoiceClrType is not null) w.Line($"ChoiceClrType = {Literal(a.ChoiceClrType)},");
        var context = a.IsApp ? "new global::Keel.Logic.AppActionContext(invocation)" : $"new global::Keel.Logic.ActionContext<{a.EntityType}>(invocation)";
        var argument = a.ParameterKind switch
        {
            ActionParameterKind.Parameters => $", ({a.ParameterType})parameter!",
            ActionParameterKind.String => ", (string)parameter!",
            ActionParameterKind.Enum => ", __Choice(parameter)",
            _ => "",
        };
        var call = $"new {a.ActionsType}().{a.Name}({context}{argument})";
        if (a.ReturnsTask) call = $"new global::System.Threading.Tasks.ValueTask({call})";
        if (a.ParameterKind == ActionParameterKind.Enum)
        {
            // The runtime passes the validated choice name; map it to the enum value at compile time (no Enum.Parse).
            w.Line("Invoke = static (invocation, parameter) =>");
            w.Open();
            w.Line($"static {a.ParameterType} __Choice(object? value) => (string?)value switch");
            w.Open();
            foreach (var c in a.Choices) w.Line($"{Literal(c.Value)} => {a.ParameterType}.{c.Value},");
            w.Line($"_ => throw new global::System.ArgumentException(\"Unknown choice.\", nameof(value)),");
            w.Close("};");
            w.Line($"return {call};");
            w.Close("},");
        }
        else
        {
            w.Line($"Invoke = static (invocation, parameter) => {call},");
        }
        w.Close("},");
    }

    private static string SelectionName(int selection) => selection switch { 0 => "None", 2 => "Multiple", _ => "Single" };

    private static string KindName(int kind) => kind switch { 1 => "Popup", 2 => "SingleChoice", _ => "Simple" };
}
