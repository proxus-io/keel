namespace Keel.Generators.Common;

/// <summary>Metadata names of the attributes/types the generators look for (no typeof: generators never load Keel.Abstractions).</summary>
internal static class KnownNames
{
    public const string EntityAttribute = "Keel.EntityAttribute";
    public const string TelemetryAttribute = "Keel.TelemetryAttribute";
    public const string EntityBaseAttribute = "Keel.EntityBaseAttribute";
    public const string MemberAttribute = "Keel.MemberAttribute";
    public const string ReferenceAttributeDefinition = "Keel.ReferenceAttribute<TTarget>";
    public const string CollectionAttributeDefinition = "Keel.CollectionAttribute<TElement>";
    public const string ManyToManyAttributeDefinition = "Keel.ManyToManyAttribute<TTarget>";
    public const string RenamedFromAttribute = "Keel.RenamedFromAttribute";
    public const string CaptionAttribute = "Keel.CaptionAttribute";
    public const string KeelModuleAttribute = "Keel.KeelModuleAttribute";
    public const string KeelModuleManifestAttribute = "Keel.KeelModuleManifestAttribute";
    public const string KeelHostAttribute = "Keel.KeelHostAttribute";
    public const string KeelRolesAttribute = "Keel.KeelRolesAttribute";
    public const string RoleDefinition = "Keel.Security.RoleDefinition";
    public const string CalculatedAttribute = "Keel.CalculatedAttribute";
    public const string UniqueAttribute = "Keel.UniqueAttribute";
    public const string RuleCriteriaAttribute = "Keel.RuleCriteriaAttribute";
    public const string ActionAttribute = "Keel.ActionAttribute";
    public const string ParametersObjectAttribute = "Keel.ParametersObjectAttribute";
    public const string EntityLogicDefinition = "Keel.Logic.EntityLogic<T>";
    public const string EntityActionsDefinition = "Keel.Logic.EntityActions<T>";
    public const string ActionContextDefinition = "Keel.Logic.ActionContext<T>";
    public const string GlobalLogic = "Keel.Logic.GlobalLogic";
    public const string InterfaceLogicDefinition = "Keel.Logic.InterfaceLogic<T>";
    public const string InterfaceActionsDefinition = "Keel.Logic.InterfaceActions<T>";
    public const string AppActions = "Keel.Logic.AppActions";
    public const string AppActionContext = "Keel.Logic.AppActionContext";
    public const string EntityViewsDefinition = "Keel.Views.EntityViews<T>";
    public const string EntityStateMachineDefinition = "Keel.Logic.EntityStateMachine<T, TState>";
    public const string AppearanceAttribute = "Keel.AppearanceAttribute";
    public const string AuditedAttribute = "Keel.AuditedAttribute";
    public const string SensitiveAttribute = "Keel.SensitiveAttribute";
    public const string FileAttribute = "Keel.FileAttribute";
    public const string AutoNumberAttribute = "Keel.AutoNumberAttribute";
    public const string CurrencyAttribute = "Keel.CurrencyAttribute";
    public const string ImportableAttribute = "Keel.ImportableAttribute";
    public const string ImportKeyAttribute = "Keel.ImportKeyAttribute";
    public const string HierarchyAttribute = "Keel.HierarchyAttribute";
    public const string UserReferenceAttribute = "Keel.UserReferenceAttribute";
    public const string TrendChartAttribute = "Keel.TrendChartAttribute";
    public const string KanbanAttribute = "Keel.KanbanAttribute";
    public const string AttachmentsAttribute = "Keel.AttachmentsAttribute";
    public const string DashboardDefinition = "Keel.Views.Dashboard";
    public const string AlarmAttribute = "Keel.AlarmAttribute";
    public const string SemanticAttribute = "Keel.SemanticAttribute";
    public const string KeelVocabularyAttribute = "Keel.KeelVocabularyAttribute";
    public const string TimeSeriesAttribute = "Keel.TimeSeriesAttribute";
    public const string TimeSeriesRollupAttribute = "Keel.TimeSeriesRollupAttribute";
    public const string TimeZoneAttribute = "Keel.TimeZoneAttribute";
    public const string WorkCalendarAttribute = "Keel.WorkCalendarAttribute";
    public const string BusinessZoneAttribute = "Keel.BusinessZoneAttribute";

    public const string KeyAttribute = "System.ComponentModel.DataAnnotations.KeyAttribute";
    public const string RequiredAttribute = "System.ComponentModel.DataAnnotations.RequiredAttribute";
    public const string MaxLengthAttribute = "System.ComponentModel.DataAnnotations.MaxLengthAttribute";
    public const string StringLengthAttribute = "System.ComponentModel.DataAnnotations.StringLengthAttribute";
    public const string RangeAttribute = "System.ComponentModel.DataAnnotations.RangeAttribute";

    public const string Guid = "System.Guid";
    public const string DateTimeOffset = "System.DateTimeOffset";
    public const string DateOnly = "System.DateOnly";
    public const string JsonElement = "System.Text.Json.JsonElement";

    /// <summary>Implicit tenant column present on every table; never a model member.</summary>
    public const string TenantColumn = "tenant_id";

    public const int DefaultDecimalPrecision = 18;
    public const int DefaultDecimalScale = 4;
}
