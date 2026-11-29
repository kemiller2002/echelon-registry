// REG-RU-002 (spec/rolling-upgrade-requirements.md): `releasedAt` and
// `migrationNotes` in the echelon.release/v2 manifest.
//
// Usage: dotnet fsi conformance/validate-release-metadata.fsx
//
// Checks, from the repository root:
// 1. schemas/release-manifest-v2.schema.json declares both fields as optional
//    strings and does not add them to `required` (records registered before
//    the fields existed stay valid);
// 2. the schema's own patterns accept and reject the expected sample values
//    (self-test), and an absent field is accepted;
// 3. every manifest under releases/ and examples/ that carries either field
//    carries a valid value. Manifests that carry neither are valid.

open System
open System.IO
open System.Text.Json
open System.Text.RegularExpressions

let parse (path: string) = JsonDocument.Parse(File.ReadAllText path)

let tryProperty (name: string) (element: JsonElement) =
    if element.ValueKind <> JsonValueKind.Object then None
    else
        match element.TryGetProperty name with
        | true, value -> Some value
        | _ -> None

let schema = parse "schemas/release-manifest-v2.schema.json"
let schemaProperties = schema.RootElement.GetProperty "properties"

let schemaPattern (field: string) =
    schemaProperties.GetProperty(field).GetProperty("pattern").GetString()

let schemaErrors =
    let required =
        schema.RootElement.GetProperty("required").EnumerateArray()
        |> Seq.map (fun item -> item.GetString())
        |> Set.ofSeq

    [ for field in [ "releasedAt"; "migrationNotes" ] do
          match tryProperty field schemaProperties with
          | None -> yield $"schema does not declare {field}"
          | Some declared ->
              if (tryProperty "type" declared |> Option.map (fun t -> t.GetString())) <> Some "string" then
                  yield $"schema {field} must be a string"
              if required.Contains field then
                  yield $"schema must not require {field}: existing release records do not carry it" ]

/// A value the schema accepts for a field: a string that matches the schema
/// pattern and, for releasedAt, a real instant.
let validReleasedAt (value: string) =
    Regex.IsMatch(value, schemaPattern "releasedAt")
    && (match DateTimeOffset.TryParse(value.Replace(":60Z", ":59Z")) with
        | true, _ -> true
        | _ -> false)

let validMigrationNotes (value: string) =
    Regex.IsMatch(value, schemaPattern "migrationNotes")
    && Uri.IsWellFormedUriString(value, UriKind.Absolute)

/// The findings for one manifest: absent fields are fine, present ones must be valid.
let manifestFindings (root: JsonElement) =
    let check field isValid =
        match tryProperty field root with
        | None -> []
        | Some value when value.ValueKind = JsonValueKind.String && isValid (value.GetString()) -> []
        | Some value -> [ $"{field} has an invalid value {value.GetRawText()}" ]

    check "releasedAt" validReleasedAt @ check "migrationNotes" validMigrationNotes

let findingsForText (json: string) =
    use doc = JsonDocument.Parse json
    manifestFindings doc.RootElement

// Self-test: backward compatible (absent), valid, and invalid cases.
let selfTests =
    [ "no fields (existing record)", """{ "schema": "echelon.release/v2" }""", 0
      "both fields valid",
      """{ "releasedAt": "2026-10-10T14:03:22Z", "migrationNotes": "https://github.com/kemiller2002/forma/blob/main/docs/migrating-0.6.md" }""", 0
      "releasedAt with fractional seconds", """{ "releasedAt": "2026-10-10T14:03:22.123Z" }""", 0
      "releasedAt only", """{ "releasedAt": "2026-10-10T14:03:22Z" }""", 0
      "migrationNotes only", """{ "migrationNotes": "https://example.org/notes" }""", 0
      "releasedAt date only", """{ "releasedAt": "2026-10-10" }""", 1
      "releasedAt with an offset", """{ "releasedAt": "2026-10-10T14:03:22+02:00" }""", 1
      "releasedAt impossible month", """{ "releasedAt": "2026-13-10T14:03:22Z" }""", 1
      "releasedAt not a string", """{ "releasedAt": 1760105002 }""", 1
      "migrationNotes relative", """{ "migrationNotes": "docs/migrating.md" }""", 1
      "migrationNotes http", """{ "migrationNotes": "http://example.org/notes" }""", 1
      "migrationNotes with space", """{ "migrationNotes": "https://example.org/a b" }""", 1
      "migrationNotes empty", """{ "migrationNotes": "" }""", 1
      "both invalid", """{ "releasedAt": "yesterday", "migrationNotes": "see wiki" }""", 2 ]

let selfTestErrors =
    selfTests
    |> List.choose (fun (name, json, expected) ->
        let actual = (findingsForText json).Length
        if actual = expected then None
        else Some $"self-test '{name}': expected {expected} findings, got {actual}")

let manifestsUnder (directory: string) =
    if Directory.Exists directory then
        Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories)
        |> Seq.filter (fun file -> file.EndsWith(".release.json") || file.EndsWith(".release.v2.json"))
        |> Seq.toList
    else []

let recordFindings =
    [ "releases"; "examples" ]
    |> List.collect manifestsUnder
    |> List.collect (fun file ->
        use doc = parse file
        manifestFindings doc.RootElement |> List.map (fun finding -> $"{file}: {finding}"))

let carried =
    [ "releases"; "examples" ]
    |> List.collect manifestsUnder
    |> List.filter (fun file ->
        use doc = parse file
        (tryProperty "releasedAt" doc.RootElement).IsSome || (tryProperty "migrationNotes" doc.RootElement).IsSome)
    |> List.length

match schemaErrors @ selfTestErrors @ recordFindings with
| [] ->
    printfn "Release metadata (REG-RU-002) PASS"
    printfn "  self-tests: %d cases, including absent fields (backward compatible)" selfTests.Length
    printfn "  records carrying releasedAt or migrationNotes: %d" carried
| errors ->
    errors |> List.iter (eprintfn "REG-RU-002: %s")
    exit 1
