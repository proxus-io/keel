; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
KEEL001 | Keel | Error | Entity class must be partial
KEEL002 | Keel | Error | Unsupported member type
KEEL003 | Keel | Error | Entity has no Guid key
KEEL004 | Keel | Error | Reference on a non-Guid member
KEEL005 | Keel | Error | Invalid telemetry time member
KEEL006 | Keel | Error | Invalid identifier
KEEL007 | Keel | Error | Assembly has no KeelModule attribute
KEEL008 | Keel | Error | Duplicate column
KEEL009 | Keel | Error | Invalid reference target
KEEL010 | Keel | Error | Invalid KeelRoles method
KEEL011 | Keel | Error | Unknown member name
KEEL012 | Keel | Error | Module dependency cycle
KEEL013 | Keel | Error | Missing module dependency
KEEL014 | Keel | Error | Invalid entity declaration
KEEL015 | Keel | Error | Duplicate module name
KEEL016 | Keel | Error | Invalid entity logic class
KEEL017 | Keel | Error | Invalid action
KEEL018 | Keel | Error | Invalid parameters object
KEEL019 | Keel | Error | Invalid calculated member
KEEL020 | Keel | Error | Invalid unique member
KEEL021 | Keel | Error | Invalid criteria
KEEL022 | Keel | Error | Invalid collection
KEEL023 | Keel | Error | Invalid delete behavior
KEEL024 | Keel | Error | Unsupported model base class
KEEL025 | Keel | Error | Invalid appearance rule
KEEL026 | Keel | Error | Invalid views class
KEEL027 | Keel | Error | Invalid audit declaration
KEEL028 | Keel | Error | Invalid translation file
KEEL030 | Keel | Error | Invalid file member
KEEL031 | Keel | Error | Invalid state machine class
KEEL032 | Keel | Error | Invalid auto-number pattern
KEEL033 | Keel | Error | Invalid auto-number member
KEEL034 | Keel | Error | Invalid import declaration
KEEL035 | Keel | Error | Invalid hierarchy
KEEL038 | Keel | Error | Invalid trend chart
KEEL039 | Keel | Error | Invalid user reference
KEEL040 | Keel | Error | Invalid member format
KEEL042 | Keel | Error | Invalid kanban board
KEEL043 | Keel | Error | Invalid reference data source
KEEL044 | Keel | Error | Invalid attachments declaration
KEEL045 | Keel | Error | Invalid alarm rule
KEEL046 | Keel | Error | Invalid relation name
KEEL047 | Keel | Error | Duplicate relation name
KEEL048 | Keel | Error | Transitive relation is not a self relation
KEEL049 | Keel | Error | Invalid relation declaration
KEEL050 | Keel | Error | Invalid semantic id
KEEL051 | Keel | Error | Unknown vocabulary prefix
KEEL052 | Keel | Error | Duplicate semantic id
KEEL053 | Keel | Error | Invalid semantic declaration
KEEL057 | Keel | Error | Invalid time series
KEEL058 | Keel | Error | Invalid time series rollup
KEEL059 | Keel | Error | Invalid time series name
KEEL064 | Keel | Error | No entity implements the interface target
KEEL065 | Keel | Error | Invalid interface logic or actions target
KEEL066 | Keel | Error | Ambiguous expanded action
KEEL067 | Keel | Error | Invalid app action
KEEL071 | Keel | Error | Invalid business zone path
KEEL072 | Keel | Error | Business zone target is not a time zone
KEEL073 | Keel | Error | Business zone path has a cycle
KEEL074 | Keel | Error | Ambiguous business zone
KEEL078 | Keel | Error | Invalid currency member
KEEL079 | Keel | Error | Invalid money member
KEEL080 | Keel | Error | Invalid unit conversion
