// REG-RU-004 (spec/rolling-upgrade-requirements.md): stalenessPolicy in the
// resolved sets, in the shape Conditor reads (Conditor docs/drift-advisory.md).
//
// Usage: dotnet fsi conformance/validate-staleness-policy.fsx
//
// Checks, from the repository root:
// 1. both schemas declare an optional stalenessPolicy with the five fields;
// 2. the resolver copies a profile's policy to the resolved set unchanged and
//    in the canonical field order, and writes nothing for a profile that
//    declares none (so existing sets stay byte-identical);
// 3. the resolver accepts a partial policy and refuses an unknown field, a
//    negative or non-integer threshold, and a non-boolean failBelowSupportedRange;
// 4. every echelon-current resolved set carries exactly the policy the
//    current profile declares (none today).

open System
open System.Diagnostics
open System.IO
open System.Security.Cryptography
open System.Text.Json
open System.Text.Json.Nodes

let fields =
    [ "warnAfterMinorsBehind"; "warnAfterMajorsBehind"; "warnAfterReleasesBehind"; "warnAfterPinAgeDays"; "failBelowSupportedRange" ]

let parse (path: string) = JsonNode.Parse(File.ReadAllText path)
let sha256 (path: string) = File.ReadAllBytes path |> SHA256.HashData |> Convert.ToHexString |> fun h -> h.ToLowerInvariant()

type Outcome =
    | Resolved of JsonNode
    | Refused of string

let resolve (profile: string) (snapshot: string) =
    let output = Path.Combine(Path.GetTempPath(), $"staleness-{Guid.NewGuid():N}.json")
    let info = ProcessStartInfo("dotnet", RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false)

    [ "fsi"; "tools/resolve-profile.fsx"; "--"; "--profile"; profile; "--snapshot"; snapshot; "--platform"; "linux-x64"; "--output"; output ]
    |> List.iter info.ArgumentList.Add

    use proc = Process.Start info
    let stdout = proc.StandardOutput.ReadToEndAsync()
    let stderr = proc.StandardError.ReadToEndAsync()
    proc.WaitForExit()

    if proc.ExitCode = 0 then
        let set = parse output
        File.Delete output
        Resolved set
    else
        Refused((stderr.Result + stdout.Result).Split([| '\n' |], 2)[0])

let fixtureDir = "examples/staleness-policy"
let fixtureProfile = Path.Combine(fixtureDir, "staleness-policy-proof.profile.json")
let fixtureSnapshot = Path.Combine(fixtureDir, "staleness-policy-proof.catalog.json")

/// A temporary profile and a snapshot that pins its digest, so the resolver
/// accepts the variant; release manifests are named by absolute path.
let variant (policy: string option) =
    let dir = Path.Combine(Path.GetTempPath(), $"staleness-variant-{Guid.NewGuid():N}")
    Directory.CreateDirectory dir |> ignore
    let profile = parse fixtureProfile
    profile.AsObject().Remove "stalenessPolicy" |> ignore
    policy |> Option.iter (fun text -> profile["stalenessPolicy"] <- JsonNode.Parse text)
    let profilePath = Path.Combine(dir, "profile.json")
    File.WriteAllText(profilePath, profile.ToJsonString())

    let snapshot = parse fixtureSnapshot
    for row in snapshot["releases"].AsArray() do
        row["manifest"] <- JsonValue.Create(Path.GetFullPath(Path.Combine(fixtureDir, "..", row["manifest"].GetValue<string>())))
    for row in snapshot["systems"].AsArray() do
        row["manifest"] <- JsonValue.Create(Path.GetFullPath(Path.Combine(fixtureDir, "..", row["manifest"].GetValue<string>())))
    let entry = snapshot["profiles"].AsArray()[0]
    entry["manifest"] <- JsonValue.Create "profile.json"
    entry["sha256"] <- JsonValue.Create(sha256 profilePath)
    let snapshotPath = Path.Combine(dir, "snapshot.json")
    File.WriteAllText(snapshotPath, snapshot.ToJsonString())
    dir, profilePath, snapshotPath

let resolveVariant (policy: string option) =
    let dir, profilePath, snapshotPath = variant policy
    let outcome = resolve profilePath snapshotPath
    Directory.Delete(dir, true)
    outcome

let policyOf (set: JsonNode) = set["stalenessPolicy"]
let results = ResizeArray<string>()
let check name ok detail = if not ok then results.Add $"{name}: {detail}"

// 1. schemas
for path in [ "schemas/profile.schema.json"; "schemas/resolved-release-set.schema.json" ] do
    let schema = parse path
    let declared = schema["properties"]["stalenessPolicy"]
    check path (not (isNull declared)) "does not declare stalenessPolicy"
    let required = schema["required"].AsArray() |> Seq.map (fun n -> n.GetValue<string>()) |> Set.ofSeq
    check path (not (required.Contains "stalenessPolicy")) "must not require stalenessPolicy"
    let definition = schema["$defs"]["stalenessPolicy"]
    let declaredFields = definition["properties"].AsObject() |> Seq.map (fun p -> p.Key) |> Seq.toList
    check path (declaredFields = fields) $"stalenessPolicy fields {declaredFields} differ from {fields}"
    check path (definition["additionalProperties"].GetValue<bool>() = false) "stalenessPolicy must refuse unknown fields"

let declared = (policyOf (parse fixtureProfile)).ToJsonString()

match resolve fixtureProfile fixtureSnapshot with
| Refused message -> results.Add $"fixture: the resolver refused a valid policy: {message}"
| Resolved set ->
    check "fixture" (not (isNull (policyOf set))) "the resolved set carries no stalenessPolicy"
    check "fixture" ((policyOf set).ToJsonString() = declared) $"the resolved policy {(policyOf set).ToJsonString()} differs from the declared {declared}"
    let order = (policyOf set).AsObject() |> Seq.map (fun p -> p.Key) |> Seq.toList
    check "fixture" (order = fields) $"field order {order} is not canonical"
    check "fixture" (isNull ((policyOf set)["warnAfterReleasesBehind"])) "a null threshold must stay null"

match resolveVariant None with
| Refused message -> results.Add $"no policy: the resolver refused a profile with none: {message}"
| Resolved set -> check "no policy" (isNull (policyOf set)) "a profile without a policy produced one"

// 3. partial policy accepted; invalid policies refused
match resolveVariant (Some """{ "warnAfterMinorsBehind": 3 }""") with
| Refused message -> results.Add $"partial policy refused: {message}"
| Resolved set -> check "partial policy" ((policyOf set).ToJsonString() = """{"warnAfterMinorsBehind":3}""") "a partial policy was not copied exactly"

let refusals =
    [ "unknown field", """{ "warnAfterWeeks": 3 }""", "unknown field 'warnAfterWeeks'"
      "negative threshold", """{ "warnAfterMinorsBehind": -1 }""", "warnAfterMinorsBehind must be a non-negative integer or null"
      "fractional threshold", """{ "warnAfterPinAgeDays": 1.5 }""", "warnAfterPinAgeDays must be a non-negative integer or null"
      "string threshold", """{ "warnAfterMajorsBehind": "1" }""", "warnAfterMajorsBehind must be a non-negative integer or null"
      "non-boolean failBelowSupportedRange", """{ "failBelowSupportedRange": "yes" }""", "failBelowSupportedRange must be a boolean"
      "policy not an object", "[1]", "stalenessPolicy must be an object" ]

for name, policy, fragment in refusals do
    match resolveVariant (Some policy) with
    | Resolved _ -> results.Add $"{name}: the resolver accepted an invalid policy"
    | Refused message -> check name (message.Contains fragment) $"refusal does not name '{fragment}': {message}"

// 4. the channel
let currentProfile = parse "profiles/echelon-current.profile.json"
let channelPolicy = policyOf currentProfile
let channel = parse "channels/echelon-current/channel.json"

for entry in channel["platforms"].AsArray() do
    let path = entry["path"].GetValue<string>()
    let set = parse path
    match isNull channelPolicy, isNull (policyOf set) with
    | true, true -> ()
    | false, false -> check path ((policyOf set).ToJsonString() = channelPolicy.ToJsonString()) "policy differs from the current profile's"
    | true, false -> results.Add $"{path}: carries a stalenessPolicy the current profile does not declare"
    | false, true -> results.Add $"{path}: lacks the stalenessPolicy the current profile declares"

match Seq.toList results with
| [] ->
    printfn "Staleness policy (REG-RU-004) PASS"
    printfn "  fixture copied exactly; %d invalid policies refused; partial policy and absent policy accepted" refusals.Length
    printfn "  echelon-current declares a policy: %b" (not (isNull channelPolicy))
| errors ->
    errors |> List.iter (eprintfn "REG-RU-004: %s")
    exit 1
