namespace Keel.Runtime.Ai;

/// <summary>
/// The JSON schema of the model's answer (structured outputs, <c>output_config.format</c>). It mirrors the CriteriaJson node types the
/// advanced filter builder can show: AND / OR groups (<c>match</c>), NOT groups (<c>negate</c>) and predicates (<c>eq</c> … <c>endsWith</c>,
/// <c>between</c>, <c>in</c>, <c>isNull</c>, <c>isNotNull</c>, <c>inPeriod</c> (value = period token, valueTo = days), plus <c>notContains</c> / <c>notIn</c> = NOT of the predicate), two levels deep
/// (the builder allows three), and relation conditions (<c>relations</c>: <c>{"relation":..,"op":"any|none","where":..}</c>) at the top level
/// and in groups with one explicit inner level (<c>relation</c> → <c>innerRelation</c>; the server allows two nested relations). It is the same for every caller (field names are plain strings checked server-side), so the provider's
/// compiled-schema cache is shared. Within structured-output limits: no recursion, every object closed and fully required (nullable
/// operands instead of optional properties), no numeric or length constraints.
/// </summary>
public static class AiFilterSchema
{
    public const string Json = """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["match", "conditions", "relations", "sets", "groups", "explanation", "warnings"],
          "properties": {
            "match": { "type": "string", "enum": ["all", "any"] },
            "conditions": { "type": "array", "items": { "$ref": "#/$defs/condition" } },
            "relations": { "type": "array", "items": { "$ref": "#/$defs/relation" } },
            "sets": { "type": "array", "items": { "type": "string" } },
            "groups": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["match", "negate", "conditions", "relations"],
                "properties": {
                  "match": { "type": "string", "enum": ["all", "any"] },
                  "negate": { "type": "boolean" },
                  "conditions": { "type": "array", "items": { "$ref": "#/$defs/condition" } },
                  "relations": { "type": "array", "items": { "$ref": "#/$defs/relation" } }
                }
              }
            },
            "explanation": { "type": "string" },
            "warnings": { "type": "array", "items": { "type": "string" } }
          },
          "$defs": {
            "relation": {
              "type": "object",
              "additionalProperties": false,
              "required": ["relation", "op", "depth", "match", "conditions", "relations"],
              "properties": {
                "relation": { "type": "string" },
                "op": { "type": "string", "enum": ["any", "none"] },
                "depth": { "type": "integer" },
                "match": { "type": "string", "enum": ["all", "any"] },
                "conditions": { "type": "array", "items": { "$ref": "#/$defs/condition" } },
                "relations": { "type": "array", "items": { "$ref": "#/$defs/innerRelation" } }
              }
            },
            "innerRelation": {
              "type": "object",
              "additionalProperties": false,
              "required": ["relation", "op", "depth", "match", "conditions"],
              "properties": {
                "relation": { "type": "string" },
                "op": { "type": "string", "enum": ["any", "none"] },
                "depth": { "type": "integer" },
                "match": { "type": "string", "enum": ["all", "any"] },
                "conditions": { "type": "array", "items": { "$ref": "#/$defs/condition" } }
              }
            },
            "operand": { "anyOf": [{ "type": "string" }, { "type": "number" }, { "type": "boolean" }, { "type": "null" }] },
            "condition": {
              "type": "object",
              "additionalProperties": false,
              "required": ["field", "op", "value", "valueTo", "values"],
              "properties": {
                "field": { "type": "string" },
                "op": {
                  "type": "string",
                  "enum": ["eq", "ne", "lt", "le", "gt", "ge", "contains", "notContains", "startsWith", "endsWith", "between", "in", "notIn", "isNull", "isNotNull", "inPeriod"]
                },
                "value": { "$ref": "#/$defs/operand" },
                "valueTo": { "$ref": "#/$defs/operand" },
                "values": { "type": "array", "items": { "anyOf": [{ "type": "string" }, { "type": "number" }] } }
              }
            }
          }
        }
        """;
}
