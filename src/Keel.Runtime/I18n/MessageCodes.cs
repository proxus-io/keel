namespace Keel.Runtime.I18n;

/// <summary>
/// Server message codes (problem <c>"code"</c>, validation <c>"errorCodes"</c>) and their English templates. Translations use the key
/// <c>msg:{code}</c>. <c>{member}</c>, <c>{entity}</c> and <c>{action}</c> arguments are captions resolved through the caller's
/// <see cref="TextSource"/>; numbers are formatted invariantly.
/// </summary>
public static class MessageCodes
{
    public const string Required = "keel.validation.required";
    public const string NotNull = "keel.validation.notNull";
    public const string NotStorable = "keel.validation.text";
    public const string MaxLength = "keel.validation.maxLength";
    /// <summary>A [TimeZone] member holds something that is not a canonical IANA zone id (<c>{max}</c> = the IANA id of a Windows id).</summary>
    public const string TimeZone = "keel.validation.timeZone";
    /// <summary>A [WorkCalendar] member holds something that is not a calendar name.</summary>
    public const string WorkCalendarName = "keel.validation.workCalendar";
    public const string Range = "keel.validation.range";
    public const string Finite = "keel.validation.finite";
    public const string Scale = "keel.validation.scale";
    public const string OutOfRange = "keel.validation.outOfRange";
    public const string Unique = "keel.validation.unique";
    public const string UniqueCombination = "keel.validation.uniqueCombination";
    /// <summary>A failed <c>[RuleCriteria]</c> (text: <c>rule:{RuleId}</c>, else the attribute's message).</summary>
    public const string Rule = "keel.validation.rule";
    /// <summary>An <c>EntityLogic.Validate</c> / veto message (literal).</summary>
    public const string Logic = "keel.validation.logic";
    /// <summary>A reference outside its data source criteria (<c>[Reference(DataSourceCriteria = ..)]</c>).</summary>
    public const string DataSource = "keel.validation.dataSource";
    public const string ValidationFailed = "keel.validation.failed";
    public const string MissingReference = "keel.missingReference";
    public const string ForbiddenCreate = "keel.forbidden.create";
    public const string ForbiddenWrite = "keel.forbidden.write";
    public const string ForbiddenDelete = "keel.forbidden.delete";
    public const string ForbiddenRead = "keel.forbidden.read";
    public const string ForbiddenMember = "keel.forbidden.member";
    public const string ReadOnlyMember = "keel.forbidden.readOnly";
    public const string ForbiddenExport = "keel.forbidden.export";
    public const string ForbiddenHistory = "keel.forbidden.history";
    public const string ForbiddenAction = "keel.forbidden.action";
    /// <summary>The state member of a state machine changes through its transitions only.</summary>
    public const string StateMember = "keel.forbidden.stateMember";
    /// <summary>An auto-numbered member is assigned by the server only.</summary>
    public const string AutoNumberMember = "keel.forbidden.autoNumber";
    /// <summary>A tree node was moved under itself or one of its descendants ([Hierarchy]).</summary>
    public const string TreeCycle = "keel.tree.cycle";
    /// <summary>A tree write would create a node deeper than the entity's MaxDepth ([Hierarchy]).</summary>
    public const string TreeDepth = "keel.tree.depth";
    /// <summary>A transition that requires a reason was run without one.</summary>
    public const string ReasonRequired = "keel.stateMachine.reasonRequired";
    public const string NotFound = "keel.notFound";
    public const string Concurrency = "concurrency";
    public const string Timeout = "timeout";
    public const string ExportTooManyRows = "export.tooManyRows";
    public const string FileInvalid = "keel.file.invalid";
    public const string FileRejected = "keel.file.rejected";
    public const string FileTooLarge = "keel.file.tooLarge";
    public const string FileType = "keel.file.type";
    /// <summary>An object already has the largest allowed number of attachments (<c>{max}</c>).</summary>
    public const string AttachmentLimit = "keel.attachment.limit";
    public const string HistoryTab = "keel.view.history";
    public const string TrendsTab = "keel.view.trends";
    public const string AttachmentsTab = "keel.view.attachments";
    /// <summary>The security tools (explain, role matrix, view-as) need an administrative role (constant body for everyone else).</summary>
    public const string ForbiddenSecurityTools = "keel.forbidden.securityTools";
    /// <summary>A request under "view as" tried an operation outside the read-only allowlist.</summary>
    public const string ViewAsReadOnly = "keel.viewAs.readOnly";
    /// <summary>The view-as token is invalid, expired, foreign or its admin is no longer administrative.</summary>
    public const string ViewAsInvalid = "keel.viewAs.invalid";
    /// <summary>Changing the tenant's branding needs an administrative role or <c>AllowBranding</c> (and no <c>DenyBranding</c>).</summary>
    public const string ForbiddenBranding = "keel.forbidden.branding";
    /// <summary>A branding color that is not <c>#rrggbb</c>.</summary>
    public const string BrandingColor = "keel.branding.color";
    /// <summary>A branding value outside its allow-list (radius, font, theme preset id, image slot).</summary>
    public const string BrandingChoice = "keel.branding.choice";
    /// <summary>A branding text that is too long or contains control characters.</summary>
    public const string BrandingText = "keel.branding.text";
    /// <summary>A branding image that is not a PNG, JPEG or WebP (sniffed from the bytes).</summary>
    public const string BrandingImage = "keel.branding.image";
    /// <summary>Bulk edit / delete needs the <c>$bulk</c> capability (no <c>DenyBulkEdit</c>) and Write (or Delete).</summary>
    public const string ForbiddenBulkEdit = "keel.forbidden.bulkEdit";
    /// <summary>A bulk request selects more rows than <c>Keel:Bulk:MaxRows</c>.</summary>
    public const string BulkTooManyRows = "bulk.tooManyRows";
    /// <summary>A member a bulk edit never sets (key, read-only, auto-numbered, state, file, Json).</summary>
    public const string BulkNotEligible = "bulk.notEligible";
    /// <summary>Another bulk request of the caller (or too many on this node) is running (429).</summary>
    public const string BulkConcurrent = "bulk.concurrent";
    /// <summary>Row result: the id does not exist or the caller cannot read it (one answer for both).</summary>
    public const string BulkNotFound = "bulk.notFound";
    /// <summary>Row result: the caller can read the row but not write (delete) it.</summary>
    public const string BulkNotWritable = "bulk.notWritable";
    /// <summary>Changing the organization's default settings needs an administrative role or <c>AllowSettings</c> (and no <c>DenySettings</c>).</summary>
    public const string ForbiddenSettings = "keel.forbidden.settings";
    /// <summary>Sharing an object set with the tenant (or changing a shared one) needs the <see cref="ForbiddenSettings"/> capability.</summary>
    public const string ForbiddenObjectSets = "keel.forbidden.objectSets";
    /// <summary>A setting key that is not registered.</summary>
    public const string SettingsUnknown = "keel.settings.unknown";
    /// <summary>A setting value outside its allow-list (choice, token, flag).</summary>
    public const string SettingsChoice = "keel.settings.choice";
    /// <summary>A whole-number setting outside its range.</summary>
    public const string SettingsRange = "keel.settings.range";
    /// <summary>A setting that cannot be stored in this layer (organization or user).</summary>
    public const string SettingsScope = "keel.settings.scope";
    /// <summary>A user preference for a setting the organization locked.</summary>
    public const string SettingsLocked = "keel.settings.locked";

    /// <summary>English templates (the built-in <c>en</c> catalog and the fallback of every lookup).</summary>
    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Required] = "Field '{member}' is required.",
        [NotNull] = "Field '{member}' cannot be null.",
        [NotStorable] = "Invalid value for field '{member}': " + Text.KeelText.NotStorableMessage,
        [MaxLength] = "Field '{member}' exceeds {max} characters.",
        [TimeZone] = "Field '{member}' must be an IANA time zone such as Europe/Berlin{max}.",
        [WorkCalendarName] = "Field '{member}' must be a work calendar name (a letter, then letters, digits, '_' or '-').",
        [Range] = "Field '{member}' must be between {min} and {max}.",
        [Finite] = "Field '{member}' must be a finite number.",
        [Scale] = "Field '{member}' allows at most {scale} decimal places.",
        [OutOfRange] = "Field '{member}' is out of range.",
        [Unique] = "{member} must be unique.",
        [UniqueCombination] = "The combination of {members} must be unique.",
        [DataSource] = "The selected {member} is not one of the allowed values.",
        [ValidationFailed] = "One or more validation errors occurred.",
        [MissingReference] = KeelQueryException.MissingReferenceMessage,
        [ForbiddenCreate] = "Creating '{entity}' is not allowed.",
        [ForbiddenWrite] = "Editing '{entity}' is not allowed.",
        [ForbiddenDelete] = "Deleting '{entity}' is not allowed.",
        [ForbiddenRead] = "Reading '{entity}' is not allowed.",
        [ForbiddenMember] = "Field '{member}' is not writable.",
        [ReadOnlyMember] = "Field '{member}' is read-only.",
        [ForbiddenExport] = "Exporting '{entity}' is not allowed.",
        [ForbiddenHistory] = "Viewing the history of '{entity}' is not allowed.",
        [ForbiddenAction] = "Running '{action}' is not allowed.",
        [StateMember] = "'{member}' changes through its transitions only.",
        [AutoNumberMember] = "'{member}' is numbered automatically.",
        [TreeCycle] = "A '{entity}' cannot be placed under itself or one of its descendants.",
        [TreeDepth] = "A '{entity}' tree cannot be deeper than {max} levels.",
        [ReasonRequired] = "Enter a reason for '{action}'.",
        [NotFound] = "Not found.",
        [Concurrency] = KeelConcurrencyException.DefaultMessage,
        [Timeout] = KeelTimeoutException.DefaultMessage,
        [ExportTooManyRows] = "The export is limited to {max} rows; narrow the filter.",
        [FileInvalid] = "The file does not exist.",
        [FileRejected] = "The file was rejected.",
        [FileTooLarge] = "The file exceeds {max} bytes.",
        [FileType] = "This file type is not allowed.",
        [AttachmentLimit] = "At most {max} attachments are allowed.",
        [HistoryTab] = "History",
        [TrendsTab] = "Trends",
        [AttachmentsTab] = "Attachments",
        [ForbiddenSecurityTools] = "Security tools require an administrative role.",
        [ViewAsReadOnly] = "Viewing as another role is read-only.",
        [ViewAsInvalid] = "The view-as session is not valid.",
        [ForbiddenBranding] = "Changing the branding is not allowed.",
        [BrandingColor] = "Enter a color as #rrggbb.",
        [BrandingChoice] = "'{value}' is not an allowed value.",
        [BrandingText] = "Enter at most {max} characters without control characters.",
        [BrandingImage] = "Upload a PNG, JPEG or WebP image.",
        [ForbiddenBulkEdit] = "Bulk editing '{entity}' is not allowed.",
        [BulkTooManyRows] = "A bulk change is limited to {max} rows; narrow the selection.",
        [BulkNotEligible] = "'{member}' cannot be changed in bulk.",
        [BulkConcurrent] = "Another bulk change is running; try again in a moment.",
        [BulkNotFound] = "The record does not exist or is not available.",
        [BulkNotWritable] = "You may not change this record.",
        [ForbiddenSettings] = "Changing the organization's default settings is not allowed.",
        [ForbiddenObjectSets] = "Sharing object sets with the organization is not allowed.",
        [SettingsUnknown] = "Unknown setting.",
        [SettingsChoice] = "'{value}' is not an allowed value.",
        [SettingsRange] = "Enter a whole number from {min} to {max}.",
        [SettingsScope] = "This setting cannot be stored at this level.",
        [SettingsLocked] = "Your organization has locked this setting.",
    };

    /// <summary>The English template of <paramref name="code"/> (the code itself when unknown).</summary>
    public static string Template(string code) =>
        English.TryGetValue(code, out var t) || ImportMessageCodes.English.TryGetValue(code, out t)
        || UserMessageCodes.English.TryGetValue(code, out t) || AlarmMessageCodes.English.TryGetValue(code, out t)
        || AiMessageCodes.English.TryGetValue(code, out t) || ScheduleMessageCodes.English.TryGetValue(code, out t) ? t : code;
}
