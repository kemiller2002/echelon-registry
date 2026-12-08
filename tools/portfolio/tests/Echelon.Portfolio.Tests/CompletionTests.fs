/// The completion program's gates. Most tests are negative controls: a false or unsupported
/// completion claim must be rejected, because a projection that accepts it would propagate it.
module Echelon.Portfolio.Tests.CompletionTests

open System
open Xunit
open Echelon.Portfolio
open Echelon.Portfolio.Completion
open Echelon.Portfolio.Domain
open Echelon.Portfolio.Json
open Echelon.Portfolio.Tests.Fixtures

let private systems = [ { Id = "aegis"; Repository = "example/aegis" } ]

/// A fully supported `complete-released` library entry; each test breaks exactly one thing.
let private released =
    { System = "aegis"
      Repository = "example/aegis"
      DeliveryType = "library"
      Authentication = [ "library-no-direct-auth" ]
      FidesIntegration = "not-applicable"
      BaselineCommit = Some "3c24723"
      BaselineObservedOn = Some today
      Build = "pass"
      TestsPassed = Some 349
      TestsFailed = Some 0
      Requirements = "complete"
      Implementation = "complete"
      ReleaseVersion = Some "2.0.2"
      ReleaseLocation = Some "https://www.nuget.org/packages/EchelonFoundry.Aegis.Core"
      DeploymentEndpoint = None
      DeployedCommit = None
      DeploymentVerifiedOn = None
      Acceptance = "complete-released"
      Modernization = "current"
      DriftReport = Some "example/aegis:conditor drift --json @ 3c24723"
      VersionExceptions = []
      Blockers = []
      Evidence = [ "example/aegis:.ros/executions/x/evidence/test-results.trx" ] }

let private blocker =
    { Id = "BLK-1"
      Class = "missing-operator-configuration"
      Requirement = "production GitHub App credentials"
      Evidence = [ "docs/deploy.md" ]
      RequiredInput = "operator supplies the App id and private key in the secret store"
      NextAction = "run the smoke test once supplied"
      UsableWork = Some "release artifacts" }

let private run (entries: SystemCompletion list) =
    Completion.all today systems { Systems = entries; UpdatedOn = Some today }

let private assertRejects code entries =
    let ds = run entries
    Assert.True(ds |> List.exists (fun d -> d.Code = code && d.Severity = Blocking), sprintf "expected %s in %A" code ds)

[<Fact>]
let ``a supported released library passes every gate`` () =
    let ds = run [ released ]
    Assert.False(Rules.hasErrors ds, sprintf "%A" ds)

[<Fact>]
let ``failing tests cannot back a completion claim`` () =
    assertRejects "CP006" [ { released with TestsFailed = Some 3 } ]

[<Fact>]
let ``a completion claim with no observed test count is rejected`` () =
    assertRejects "CP006" [ { released with TestsPassed = None; TestsFailed = None } ]

[<Fact>]
let ``zero passing tests cannot back a completion claim`` () =
    assertRejects "CP006" [ { released with TestsPassed = Some 0 } ]

[<Fact>]
let ``a completion claim with an unbuilt baseline is rejected`` () =
    assertRejects "CP006" [ { released with Build = "not-run" } ]

[<Fact>]
let ``a completion claim without evidence is rejected`` () =
    assertRejects "CP006" [ { released with Evidence = [] } ]

[<Fact>]
let ``a completion claim with open blockers is rejected`` () =
    assertRejects "CP006" [ { released with Blockers = [ blocker ] } ]

[<Fact>]
let ``a completion claim with partial requirements is rejected`` () =
    assertRejects "CP006" [ { released with Requirements = "partial" } ]

[<Fact>]
let ``a completion claim without a baseline commit is rejected`` () =
    assertRejects "CP006" [ { released with BaselineCommit = None } ]

[<Fact>]
let ``a methodology may be complete without a build`` () =
    let ds =
        run [ { released with DeliveryType = "discipline"; Build = "not-applicable"; TestsPassed = None; TestsFailed = None; Acceptance = "complete-published"; ReleaseVersion = None; ReleaseLocation = None } ]

    Assert.False(Rules.hasErrors ds, sprintf "%A" ds)

[<Fact>]
let ``an application cannot skip its build by calling it not applicable`` () =
    assertRejects "CP006" [ { released with DeliveryType = "application"; Build = "not-applicable" } ]

[<Fact>]
let ``released requires a version and location`` () =
    assertRejects "CP007" [ { released with ReleaseLocation = None } ]

[<Fact>]
let ``deployed requires a verified endpoint and commit`` () =
    assertRejects "CP007" [ { released with Acceptance = "complete-deployed"; DeploymentEndpoint = Some "https://x.example" } ]

[<Fact>]
let ``deployment-blocked requires a blocker`` () =
    assertRejects "CP008" [ { released with Acceptance = "deployment-blocked" } ]

[<Fact>]
let ``a blocker without a next action or evidence is rejected`` () =
    assertRejects "CP008" [ { released with Acceptance = "incomplete"; Blockers = [ { blocker with NextAction = ""; Evidence = [] } ] } ]

[<Fact>]
let ``an unknown blocker class is rejected`` () =
    assertRejects "CP005" [ { released with Acceptance = "incomplete"; Blockers = [ { blocker with Class = "someday" } ] } ]

[<Fact>]
let ``an unregistered system is rejected`` () =
    assertRejects "CP002" [ released; { released with System = "ghost" } ]

[<Fact>]
let ``a system hosted outside its registered repository is rejected`` () =
    assertRejects "CP002" [ { released with Repository = "example/elsewhere" } ]

[<Fact>]
let ``every registered system must be covered`` () =
    let ds = Completion.all today (systems @ [ { Id = "fides"; Repository = "example/fides" } ]) { Systems = [ released ]; UpdatedOn = None }
    Assert.Contains("CP004", codes ds)

[<Fact>]
let ``duplicate entries are rejected`` () =
    assertRejects "CP003" [ released; released ]

[<Fact>]
let ``a baseline observed in the future is rejected`` () =
    assertRejects "CP009" [ { released with BaselineObservedOn = Some(today.AddDays 1) } ]

[<Fact>]
let ``a baseline commit must be a hex sha`` () =
    assertRejects "CP009" [ { released with BaselineCommit = Some "main" } ]

[<Fact>]
let ``an assessed system must classify authentication`` () =
    assertRejects "CP010" [ { released with Authentication = [] } ]

[<Fact>]
let ``a user-facing system cannot mark Fides not applicable`` () =
    assertRejects "CP010" [ { released with DeliveryType = "application"; Authentication = [ "authentication-required" ] } ]

[<Fact>]
let ``a user-facing system cannot be complete before Fides is integrated`` () =
    assertRejects "CP010" [ { released with DeliveryType = "application"; Authentication = [ "authentication-required" ]; FidesIntegration = "pending" } ]

[<Fact>]
let ``not-assessed is an honest initial state`` () =
    let entry =
        { released with
            Acceptance = "not-assessed"
            Authentication = []
            Requirements = "unknown"
            Implementation = "unknown"
            Build = "not-run"
            TestsPassed = None
            TestsFailed = None
            BaselineCommit = None
            BaselineObservedOn = None
            Evidence = [] }

    let ds = run [ entry ]
    Assert.False(Rules.hasErrors ds, sprintf "%A" ds)

let private document =
    """{
  "schema": "echelon.portfolio-completion/v1",
  "classification": "public",
  "program": { "id": "PCP-001", "updatedOn": "2026-11-25" },
  "systems": [
    { "system": "aegis", "repository": "example/aegis", "deliveryType": "library",
      "authentication": ["library-no-direct-auth"], "fidesIntegration": "not-applicable",
      "baseline": { "commit": "3c24723", "observedOn": "2026-11-25", "build": "pass", "tests": { "passed": 349, "failed": 0 } },
      "requirements": "complete", "implementation": "complete",
      "release": { "version": "2.0.2", "location": "nuget" },
      "acceptance": "complete-released", "evidence": ["e"], "blockers": [],
      "modernization": { "status": "current", "driftReport": "conditor drift", "channel": "echelon-current 1.43.0" } }
  ]
}"""

let private parsed (text: string) =
    match parseObject text with
    | Ok o -> Completion.parse o
    | Error e -> failwith e

[<Fact>]
let ``the document parses into the domain without diagnostics`` () =
    let program, ds = parsed document
    Assert.Empty ds
    Assert.Equal(Some 349, program.Systems.Head.TestsPassed)
    Assert.False(Rules.hasErrors (Completion.all today systems program))

[<Fact>]
let ``an unknown key is rejected by the closed schema`` () =
    let _, ds = parsed (document.Replace("\"requirements\": \"complete\"", "\"requirements\": \"complete\", \"internalNotes\": \"x\""))
    Assert.Contains("CP020", codes ds)

[<Fact>]
let ``a non-public document is rejected`` () =
    let _, ds = parsed (document.Replace("\"classification\": \"public\"", "\"classification\": \"internal\""))
    Assert.Contains("CP001", codes ds)

[<Fact>]
let ``rendering is deterministic and reports no percentage`` () =
    let doc =
        match parseObject document with
        | Ok o -> o
        | Error e -> failwith e

    let a = Completion.markdown doc
    Assert.Equal(a, Completion.markdown doc)
    Assert.DoesNotContain("%", a)
    Assert.Contains("| complete-released | 1 |", a)

[<Fact>]
let ``a system behind the approved channel cannot be complete`` () =
    assertRejects "CP011" [ { released with Modernization = "behind" } ]

[<Fact>]
let ``unknown modernization cannot back a completion claim`` () =
    assertRejects "CP011" [ { released with Modernization = "unknown" } ]

[<Fact>]
let ``a completion claim without a drift report is rejected`` () =
    assertRejects "CP011" [ { released with DriftReport = None } ]

[<Fact>]
let ``a version exception without a remediation work item is rejected`` () =
    assertRejects
        "CP011"
        [ { released with
              Modernization = "exception"
              VersionExceptions = [ { Component = "forma"; PinnedVersion = "1.0.1"; Blocker = "REG-RU-007"; RemediationWorkItem = "" } ] } ]

[<Fact>]
let ``a documented version exception may accompany completion`` () =
    let ds =
        run
            [ { released with
                  Modernization = "exception"
                  VersionExceptions = [ { Component = "forma"; PinnedVersion = "1.0.1"; Blocker = "Conditor does not yet qualify 1.3.1 (REG-RU-007)"; RemediationWorkItem = "conditor:WI-0200" } ] } ]

    Assert.False(Rules.hasErrors ds, sprintf "%A" ds)

[<Fact>]
let ``exception status without any recorded exception is rejected`` () =
    assertRejects "CP011" [ { released with Modernization = "exception" } ]
