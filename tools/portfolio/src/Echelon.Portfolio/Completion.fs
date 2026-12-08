/// Portfolio completion program (PCP): a machine-readable, evidence-backed projection of where each
/// registered system stands against its definition of done. It does not own requirements, work items
/// or evidence — each repository does — it only projects them and refuses claims the projection
/// itself cannot support. Pure: parsing, rules and rendering take values and return values.
module Echelon.Portfolio.Completion

open System
open System.Text.Json.Nodes
open System.Text.RegularExpressions
open Echelon.Portfolio.Domain
open Echelon.Portfolio.Json

[<Literal>]
let CompletionSchema = "echelon.portfolio-completion/v1"

module CompletionVocabulary =
    let deliveryTypes =
        set [ "library"; "cli"; "discipline"; "application"; "hosted-service"; "research"; "website" ]

    /// Final acceptance states (portfolio prompt §23). `not-assessed` is the honest initial state.
    let acceptances =
        set
            [ "complete-deployed"
              "complete-released"
              "complete-published"
              "deployment-blocked"
              "incomplete"
              "superseded"
              "research-only"
              "not-assessed" ]

    let completeAcceptances =
        set [ "complete-deployed"; "complete-released"; "complete-published" ]

    let authentication =
        set
            [ "public-anonymous"
              "optional-authenticated"
              "authentication-required"
              "admin-authentication-required"
              "service-workload-identity"
              "local-cli-no-fides"
              "library-no-direct-auth"
              "mixed-public-protected" ]

    /// Categories under which a human user signs in, so Fides is applicable.
    let fidesApplicable =
        set
            [ "optional-authenticated"
              "authentication-required"
              "admin-authentication-required"
              "mixed-public-protected" ]

    let fidesIntegration = set [ "not-applicable"; "integrated"; "pending"; "unknown" ]
    let builds = set [ "pass"; "fail"; "not-run"; "not-applicable" ]
    let statuses = set [ "complete"; "partial"; "missing"; "not-applicable"; "unknown" ]

    /// Modernization state (§36), normally derived from `conditor drift --json` against the
    /// approved channel. `exception` is allowed only with a blocker and a remediation work item.
    let modernization = set [ "current"; "behind"; "exception"; "unknown"; "not-applicable" ]

    let blockerClasses =
        set
            [ "technical"
              "dependency"
              "missing-access"
              "missing-infrastructure"
              "missing-operator-configuration"
              "irreversible-business-decision"
              "owner-authorization" ]

type Blocker =
    { Id: string
      Class: string
      Requirement: string
      Evidence: string list
      RequiredInput: string
      NextAction: string
      UsableWork: string option }

type VersionException =
    { Component: string
      PinnedVersion: string
      Blocker: string
      RemediationWorkItem: string }

type SystemCompletion =
    { System: string
      Repository: string
      DeliveryType: string
      Authentication: string list
      FidesIntegration: string
      BaselineCommit: string option
      BaselineObservedOn: DateOnly option
      Build: string
      TestsPassed: int option
      TestsFailed: int option
      Requirements: string
      Implementation: string
      ReleaseVersion: string option
      ReleaseLocation: string option
      DeploymentEndpoint: string option
      DeployedCommit: string option
      DeploymentVerifiedOn: DateOnly option
      Acceptance: string
      Modernization: string
      DriftReport: string option
      VersionExceptions: VersionException list
      Blockers: Blocker list
      Evidence: string list }

type Program =
    { Systems: SystemCompletion list
      UpdatedOn: DateOnly option }

// ---------------------------------------------------------------------------------------------
// Closed schema
// ---------------------------------------------------------------------------------------------

let documentKeys =
    set [ "schema"; "classification"; "program"; "systems"; "sessions" ]

let programKeys = set [ "id"; "updatedOn"; "coordination"; "continuation" ]

let systemKeys =
    set
        [ "system"
          "repository"
          "deliveryType"
          "authentication"
          "authenticationBasis"
          "fidesIntegration"
          "baseline"
          "requirements"
          "implementation"
          "release"
          "deployment"
          "acceptance"
          "modernization"
          "blockers"
          "evidence"
          "notes" ]

let baselineKeys = set [ "commit"; "observedOn"; "observedBy"; "build"; "tests" ]
let testsKeys = set [ "passed"; "failed" ]
let releaseKeys = set [ "version"; "location" ]
let deploymentKeys = set [ "endpoint"; "commit"; "verifiedOn" ]
let modernizationKeys = set [ "status"; "driftReport"; "channel"; "observedOn"; "exceptions" ]
let exceptionKeys = set [ "component"; "pinnedVersion"; "blocker"; "remediationWorkItem" ]

let blockerKeys =
    set [ "id"; "class"; "requirement"; "evidence"; "dependencies"; "attempted"; "requiredInput"; "usableWork"; "nextAction" ]

let sessionKeys =
    set [ "date"; "workItems"; "pullRequests"; "decisions"; "releases"; "deployments"; "blockersOpened"; "nextActions" ]

let private unknownKeys (allowed: Set<string>) (subject: string) (o: JsonObject) =
    o
    |> Seq.map (fun kv -> kv.Key)
    |> Seq.filter (fun k -> not (allowed.Contains k))
    |> Seq.map (fun k -> diagnostic "CP020" Blocking subject $"unknown key '{k}' (closed public schema)")
    |> List.ofSeq

let private nested name allowed subject o =
    tryObject name o
    |> Option.map (unknownKeys allowed $"{subject}.{name}")
    |> Option.defaultValue []

let private parseBlocker (o: JsonObject) : Blocker =
    { Id = tryString "id" o |> Option.defaultValue ""
      Class = tryString "class" o |> Option.defaultValue ""
      Requirement = tryString "requirement" o |> Option.defaultValue ""
      Evidence = strings "evidence" o
      RequiredInput = tryString "requiredInput" o |> Option.defaultValue ""
      NextAction = tryString "nextAction" o |> Option.defaultValue ""
      UsableWork = tryString "usableWork" o }

let parseSystem (o: JsonObject) : SystemCompletion * Diagnostic list =
    let id = tryString "system" o |> Option.defaultValue "<missing system>"
    let baseline = tryObject "baseline" o
    let tests = baseline |> Option.bind (tryObject "tests")
    let release = tryObject "release" o
    let deployment = tryObject "deployment" o
    let modernization = tryObject "modernization" o
    let str name = tryString name o |> Option.defaultValue ""

    let entry =
        { System = id
          Repository = str "repository"
          DeliveryType = str "deliveryType"
          Authentication = strings "authentication" o
          FidesIntegration = str "fidesIntegration"
          BaselineCommit = baseline |> Option.bind (tryString "commit")
          BaselineObservedOn = baseline |> Option.bind (tryDate "observedOn")
          Build = baseline |> Option.bind (tryString "build") |> Option.defaultValue "not-run"
          TestsPassed = tests |> Option.bind (tryInt "passed")
          TestsFailed = tests |> Option.bind (tryInt "failed")
          Requirements = str "requirements"
          Implementation = str "implementation"
          ReleaseVersion = release |> Option.bind (tryString "version")
          ReleaseLocation = release |> Option.bind (tryString "location")
          DeploymentEndpoint = deployment |> Option.bind (tryString "endpoint")
          DeployedCommit = deployment |> Option.bind (tryString "commit")
          DeploymentVerifiedOn = deployment |> Option.bind (tryDate "verifiedOn")
          Acceptance = str "acceptance"
          Modernization = modernization |> Option.bind (tryString "status") |> Option.defaultValue "unknown"
          DriftReport = modernization |> Option.bind (tryString "driftReport")
          VersionExceptions =
            modernization
            |> Option.map (objects "exceptions")
            |> Option.defaultValue []
            |> List.map (fun e ->
                { Component = tryString "component" e |> Option.defaultValue ""
                  PinnedVersion = tryString "pinnedVersion" e |> Option.defaultValue ""
                  Blocker = tryString "blocker" e |> Option.defaultValue ""
                  RemediationWorkItem = tryString "remediationWorkItem" e |> Option.defaultValue "" })
          Blockers = objects "blockers" o |> List.map parseBlocker
          Evidence = strings "evidence" o }

    let shapeDiags =
        unknownKeys systemKeys id o
        @ nested "baseline" baselineKeys id o
        @ (baseline |> Option.map (nested "tests" testsKeys $"{id}.baseline") |> Option.defaultValue [])
        @ nested "release" releaseKeys id o
        @ nested "deployment" deploymentKeys id o
        @ nested "modernization" modernizationKeys id o
        @ (modernization
           |> Option.map (objects "exceptions" >> List.collect (unknownKeys exceptionKeys $"{id}.modernization.exception"))
           |> Option.defaultValue [])
        @ (objects "blockers" o
           |> List.collect (fun b -> unknownKeys blockerKeys $"""{id}.blocker {tryString "id" b |> Option.defaultValue "?"}""" b))

    entry, shapeDiags

/// Parse a completion document. Returns the program and any document-level diagnostics.
let parse (doc: JsonObject) : Program * Diagnostic list =
    let parsed = objects "systems" doc |> List.map parseSystem
    let program = tryObject "program" doc

    let docDiags =
        unknownKeys documentKeys "portfolio/completion.json" doc
        @ (program |> Option.map (unknownKeys programKeys "program") |> Option.defaultValue [])
        @ (objects "sessions" doc |> List.collect (unknownKeys sessionKeys "session"))
        @ (if tryString "schema" doc <> Some CompletionSchema then
               [ diagnostic "CP001" Blocking "portfolio/completion.json" "wrong or missing schema" ]
           else
               [])
        @ (if tryString "classification" doc <> Some "public" then
               [ diagnostic "CP001" Blocking "portfolio/completion.json" "document classification must be 'public'" ]
           else
               [])

    { Systems = parsed |> List.map fst
      UpdatedOn = program |> Option.bind (tryDate "updatedOn") },
    docDiags @ (parsed |> List.collect snd)

// ---------------------------------------------------------------------------------------------
// Rules. Each maps (registered systems, program) to diagnostics.
// ---------------------------------------------------------------------------------------------

let private isComplete (s: SystemCompletion) =
    CompletionVocabulary.completeAcceptances.Contains s.Acceptance

/// CP002 every entry names a system registered in registry/systems-v2.json, hosted where registered.
let registeredSystems (systems: SystemIdentity list) (p: Program) =
    let hostOf =
        systems |> List.map (fun s -> s.Id, s.Repository.ToLowerInvariant()) |> Map.ofList

    p.Systems
    |> List.choose (fun s ->
        match hostOf.TryFind s.System with
        | None -> Some(diagnostic "CP002" Blocking s.System "system is not in registry/systems-v2.json")
        | Some repo when repo <> s.Repository.ToLowerInvariant() ->
            Some(diagnostic "CP002" Blocking s.System $"repository '{s.Repository}' differs from registry '{repo}'")
        | Some _ -> None)

/// CP003 one entry per system.
let duplicateSystems (p: Program) =
    p.Systems
    |> List.countBy (fun s -> s.System)
    |> List.filter (fun (_, n) -> n > 1)
    |> List.map (fun (id, _) -> diagnostic "CP003" Blocking id "duplicate completion entry")

/// CP004 the inventory gate: every registered system appears in the program.
let everySystemCovered (systems: SystemIdentity list) (p: Program) =
    let covered = p.Systems |> List.map (fun s -> s.System) |> Set.ofList

    systems
    |> List.filter (fun s -> not (covered.Contains s.Id))
    |> List.map (fun s -> diagnostic "CP004" Blocking s.Id "registered system has no completion entry")

/// CP005 closed vocabularies.
let vocabulary (p: Program) =
    let check (allowed: Set<string>) field value subject =
        if allowed.Contains value then [] else [ diagnostic "CP005" Blocking subject $"{field} '{value}' is not allowed" ]

    p.Systems
    |> List.collect (fun s ->
        check CompletionVocabulary.deliveryTypes "deliveryType" s.DeliveryType s.System
        @ check CompletionVocabulary.acceptances "acceptance" s.Acceptance s.System
        @ check CompletionVocabulary.fidesIntegration "fidesIntegration" s.FidesIntegration s.System
        @ check CompletionVocabulary.builds "baseline.build" s.Build s.System
        @ check CompletionVocabulary.modernization "modernization.status" s.Modernization s.System
        @ check CompletionVocabulary.statuses "requirements" s.Requirements s.System
        @ check CompletionVocabulary.statuses "implementation" s.Implementation s.System
        @ (s.Authentication |> List.collect (fun a -> check CompletionVocabulary.authentication "authentication" a s.System))
        @ (s.Blockers
           |> List.collect (fun b -> check CompletionVocabulary.blockerClasses "blocker class" b.Class $"{s.System}/{b.Id}")))

/// CP006 a completion claim must be supported: complete requirements and implementation, no open
/// blockers, cited evidence, and an observed passing baseline with no failing tests.
let completionRequiresEvidence (p: Program) =
    p.Systems
    |> List.filter isComplete
    |> List.collect (fun s ->
        let fail msg = [ diagnostic "CP006" Blocking s.System msg ]

        (if s.Requirements <> "complete" then fail "claimed complete but requirements are not complete" else [])
        @ (if s.Implementation <> "complete" then fail "claimed complete but implementation is not complete" else [])
        @ (if not (List.isEmpty s.Blockers) then fail "claimed complete with open blockers" else [])
        @ (if List.isEmpty s.Evidence then fail "claimed complete without evidence" else [])
        @ (if s.BaselineCommit.IsNone || s.BaselineObservedOn.IsNone then
               fail "claimed complete without an observed baseline commit and date"
           else
               [])
        @ (match s.Build with
           | "pass" ->
               match s.TestsPassed, s.TestsFailed with
               | Some passed, Some 0 when passed > 0 -> []
               | Some _, Some failed when failed > 0 -> fail $"claimed complete with {failed} failing test(s)"
               | _ -> fail "claimed complete without an observed passing test count"
           | "not-applicable" when s.DeliveryType = "discipline" || s.DeliveryType = "research" -> []
           | other -> fail $"claimed complete with baseline build '{other}'"))

/// CP007 release and deployment claims carry what a reader needs to check them.
let releaseAndDeploymentRecorded (p: Program) =
    p.Systems
    |> List.collect (fun s ->
        let fail msg = [ diagnostic "CP007" Blocking s.System msg ]

        (if (s.Acceptance = "complete-released" || s.Acceptance = "complete-deployed")
            && (s.ReleaseVersion.IsNone || s.ReleaseLocation.IsNone) then
             fail $"'{s.Acceptance}' requires release.version and release.location"
         else
             [])
        @ (if s.Acceptance = "complete-deployed"
              && (s.DeploymentEndpoint.IsNone || s.DeployedCommit.IsNone || s.DeploymentVerifiedOn.IsNone) then
               fail "'complete-deployed' requires deployment.endpoint, deployment.commit and deployment.verifiedOn"
           else
               []))

/// CP008 a blocked or incomplete system names its blocker(s) with the fields a successor needs (§21).
let blockersActionable (p: Program) =
    p.Systems
    |> List.collect (fun s ->
        let missing (b: Blocker) =
            [ "id", b.Id; "requirement", b.Requirement; "requiredInput", b.RequiredInput; "nextAction", b.NextAction ]
            |> List.filter (fun (_, v) -> String.IsNullOrWhiteSpace v)
            |> List.map fst
            |> List.append (if List.isEmpty b.Evidence then [ "evidence" ] else [])

        (s.Blockers
         |> List.choose (fun b ->
             match missing b with
             | [] -> None
             | fields ->
                 Some(diagnostic "CP008" Blocking $"{s.System}/{b.Id}" $"""blocker lacks {String.Join(", ", fields)}""")))
        @ (if s.Acceptance = "deployment-blocked" && List.isEmpty s.Blockers then
               [ diagnostic "CP008" Blocking s.System "'deployment-blocked' requires at least one blocker" ]
           else
               []))

/// CP009 observations are dated, not in the future, and name a commit.
let baselinesWellFormed (today: DateOnly) (p: Program) =
    let sha = Regex("^[0-9a-f]{7,40}$")

    p.Systems
    |> List.collect (fun s ->
        (match s.BaselineObservedOn with
         | Some d when d > today ->
             let shown = d.ToString "yyyy-MM-dd"
             [ diagnostic "CP009" Blocking s.System $"baseline observed in the future ({shown})" ]
         | _ -> [])
        @ (match s.BaselineCommit with
           | Some c when not (sha.IsMatch c) -> [ diagnostic "CP009" Blocking s.System $"baseline commit '{c}' is not a hex sha" ]
           | _ -> [])
        @ (match s.TestsPassed, s.TestsFailed with
           | Some n, _ when n < 0 -> [ diagnostic "CP009" Blocking s.System "negative test count" ]
           | _, Some n when n < 0 -> [ diagnostic "CP009" Blocking s.System "negative test count" ]
           | _ -> []))

/// CP010 authentication applicability is classified once assessed, and Fides integration is
/// consistent with it; a complete user-facing system has Fides integrated (§20).
let authenticationConsistent (p: Program) =
    p.Systems
    |> List.collect (fun s ->
        let needsFides =
            s.Authentication |> List.exists CompletionVocabulary.fidesApplicable.Contains

        (if List.isEmpty s.Authentication && s.Acceptance <> "not-assessed" then
             [ diagnostic "CP010" Blocking s.System "authentication applicability is not classified" ]
         else
             [])
        @ (if needsFides && s.FidesIntegration = "not-applicable" then
               [ diagnostic "CP010" Blocking s.System "user sign-in is applicable, so Fides integration cannot be 'not-applicable'" ]
           else
               [])
        @ (if needsFides && isComplete s && s.FidesIntegration <> "integrated" then
               [ diagnostic "CP010" Blocking s.System "claimed complete but Fides integration is not 'integrated'" ]
           else
               [])
        @ (if s.DeliveryType = "library"
              && s.Authentication |> List.exists (fun a -> a <> "library-no-direct-auth") then
               [ diagnostic "CP010" Advisory s.System "a library normally has no direct authentication" ]
           else
               []))

/// CP011 the modernization acceptance gate (§36): no completion while component drift is behind
/// or unknown, and every version exception names its blocker and remediation work item.
let modernizationGate (p: Program) =
    p.Systems
    |> List.collect (fun s ->
        let incomplete =
            s.VersionExceptions
            |> List.filter (fun e ->
                [ e.Component; e.PinnedVersion; e.Blocker; e.RemediationWorkItem ]
                |> List.exists String.IsNullOrWhiteSpace)
            |> List.map (fun e ->
                diagnostic "CP011" Blocking s.System $"version exception '{e.Component}' lacks component, pinnedVersion, blocker or remediationWorkItem")

        let claim =
            if not (isComplete s) then
                []
            else
                match s.Modernization with
                | "current"
                | "not-applicable" -> []
                | "exception" when not (List.isEmpty s.VersionExceptions) -> []
                | "exception" -> [ diagnostic "CP011" Blocking s.System "'exception' modernization requires at least one recorded exception" ]
                | other -> [ diagnostic "CP011" Blocking s.System $"claimed complete with modernization '{other}'" ]

        let evidence =
            if isComplete s && s.Modernization <> "not-applicable" && s.DriftReport.IsNone then
                [ diagnostic "CP011" Blocking s.System "claimed complete without a drift report reference" ]
            else
                []

        incomplete @ claim @ evidence)

let all (today: DateOnly) (systems: SystemIdentity list) (p: Program) : Diagnostic list =
    [ registeredSystems systems p
      duplicateSystems p
      everySystemCovered systems p
      vocabulary p
      completionRequiresEvidence p
      releaseAndDeploymentRecorded p
      blockersActionable p
      baselinesWellFormed today p
      authenticationConsistent p
      modernizationGate p ]
    |> List.concat

// ---------------------------------------------------------------------------------------------
// Render. Counts by state, never a single completion percentage (§23).
// ---------------------------------------------------------------------------------------------

let private cell (s: string) =
    s.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ").Trim()

let private orDash (o: string option) =
    o |> Option.map cell |> Option.defaultValue "—"

let private tests (s: SystemCompletion) =
    match s.TestsPassed, s.TestsFailed with
    | Some p, Some f -> $"{p} passed / {f} failed"
    | Some p, None -> $"{p} passed"
    | _ -> "—"

let markdown (doc: JsonObject) : string =
    let program, _ = parse doc

    let counts =
        program.Systems
        |> List.countBy (fun s -> s.Acceptance)
        |> List.sortBy fst
        |> List.map (fun (a, n) -> $"| {cell a} | {n} |")

    let rows =
        program.Systems
        |> List.sortBy (fun s -> s.System)
        |> List.map (fun s ->
            let sha = s.BaselineCommit |> Option.map (fun c -> $"`{c.Substring(0, min 7 c.Length)}`")
            let observed = s.BaselineObservedOn |> Option.map (fun d -> d.ToString "yyyy-MM-dd")
            let auth = String.Join(", ", s.Authentication)

            $"| `{cell s.System}` | [{cell s.Repository}](https://github.com/{cell s.Repository}) | {cell s.DeliveryType} | {cell s.Acceptance} | {cell s.Requirements} | {cell s.Implementation} | {cell s.Build} | {tests s} | {orDash sha} {orDash observed} | {cell auth} | {cell s.FidesIntegration} | {cell s.Modernization} | {orDash s.ReleaseVersion} | {orDash s.DeploymentEndpoint} | {List.length s.Blockers} |")

    let blockers =
        program.Systems
        |> List.sortBy (fun s -> s.System)
        |> List.collect (fun s ->
            s.Blockers
            |> List.map (fun b ->
                $"| `{cell s.System}` | {cell b.Id} | {cell b.Class} | {cell b.Requirement} | {cell b.RequiredInput} | {cell b.NextAction} |"))

    let notComplete =
        program.Systems
        |> List.filter (fun s -> not (isComplete s) && s.Acceptance <> "superseded" && s.Acceptance <> "research-only")
        |> List.map (fun s -> s.System)
        |> List.sort

    [ "# Echelon portfolio completion program"
      ""
      "<!-- Generated by tools/portfolio from portfolio/completion.json. Do not edit by hand: run"
      "     `dotnet run --project tools/portfolio/src/Echelon.Portfolio.Cli -- render --root .` -->"
      ""
      $"""Projection updated: {program.UpdatedOn |> Option.map (fun d -> d.ToString("yyyy-MM-dd")) |> Option.defaultValue "unknown"}. Each repository remains authoritative for its own requirements, work items and evidence; this view only projects them, and its validator rejects completion claims the cited evidence cannot support."""
      ""
      "## Acceptance by state"
      ""
      "There is deliberately no overall completion percentage."
      ""
      "| Acceptance | Systems |"
      "| --- | --- |" ]
    @ counts
    @ [ ""
        $"""Not yet complete ({List.length notComplete}): {String.Join(", ", notComplete |> List.map (fun s -> $"`{s}`"))}"""
        ""
        "## Systems"
        ""
        "| System | Repository | Type | Acceptance | Requirements | Implementation | Build | Tests | Baseline | Authentication | Fides | Modernization | Release | Endpoint | Blockers |"
        "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |" ]
    @ rows
    @ [ ""; "## Open blockers"; "" ]
    @ (if List.isEmpty blockers then
           [ "None recorded." ]
       else
           [ "| System | Blocker | Class | Unmet requirement | Required input | Next action |"
             "| --- | --- | --- | --- | --- | --- |" ]
           @ blockers)
    @ [ "" ]
    |> String.concat "\n"
