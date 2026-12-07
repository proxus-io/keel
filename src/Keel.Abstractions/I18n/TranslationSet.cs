namespace Keel.I18n;

/// <summary>
/// The translations of one locale contributed by a module (generated from <c>i18n/{locale}.json</c> as C# literals: no file IO, resource
/// lookup or JSON parsing at runtime) or by the host. Keys follow the model ids: <c>entity:{EntityId}</c>, <c>member:{MemberId}</c>,
/// <c>enum:{MemberId}.{Value}</c>, <c>calc:{CalculatedId}</c>, <c>collection:{CollectionId}</c>, <c>action:{ActionId}</c>,
/// <c>action:{ActionId}.confirmation</c>, <c>choice:{ActionId}.{Value}</c>, <c>nav:{Group}</c>, <c>view:{ViewId}</c>,
/// <c>layout:{ViewId}/{NodeId}</c>, <c>rule:{RuleId}</c>, <c>unique:{EntityId}.{KeyName}</c>, <c>kanban:{EntityId}.{BoardName}</c> and <c>msg:{code}</c>.
/// </summary>
public sealed record TranslationSet(string Locale, IReadOnlyList<TranslationEntry> Entries);

/// <summary>One translated text; placeholders are <c>{name}</c>.</summary>
public readonly record struct TranslationEntry(string Key, string Text);
