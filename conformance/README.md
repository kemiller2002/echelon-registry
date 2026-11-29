# Echelon Integration Conformance

A component is conformant only if its core behavior survives optional integration loss.

Required scenarios:

| Scenario | Core result | Integration result |
|---|---|---|
| component alone | PASS | unavailable |
| component + empty registry | PASS | unavailable |
| component + compatible provider | PASS | available |
| provider not installed | PASS | unavailable |
| provider declared but inaccessible | PASS | misconfigured |
| provider contract incompatible | PASS | misconfigured |
| full supported ecosystem | PASS | available |

A test suite MUST NOT convert `unavailable` into a failing core-health result.

Financial/time integrations MUST additionally prove idempotency: replaying the same operation ID cannot create a second domain record.


## Distribution contract proof

`validate-distribution-fixtures.fsx` is a dependency-free F# conformance check for the first Registry distribution vertical slice.

It proves that:

- all distribution schema documents are parseable JSON;
- canonical system ids and aliases in `registry/systems-v2.json` do not collide;
- every `plannedCapabilities` entry in `registry/systems-v2.json` has a unique id, a `plannedOwner` that is a known canonical system id, `status` `planned`, a decision and a next action, and none of its capability ids is provided by any system, including the planned owner;
- the proof profile selects the real Ordo `v1.4.0` release;
- profile, release and catalog snapshot SHA-256 identities match the exact checked-in bytes;
- the resolved release set matches the selected release version, repository, tag, commit, stage and distribution class;
- the selected release is active;
- the profile permits the release stage and target platform;
- every resolved artifact exists in the release manifest with the same digest; and
- the release contains an executable artifact for the resolved platform.

Run it from the repository root:

```bash
dotnet fsi conformance/validate-distribution-fixtures.fsx
```

The proof fixture intentionally uses one real published Ordo release. It is a contract/conformance seed, not the final Echelon engineering or Indy Init profile.

## Released Conditor qualification (REG-RU-007)

`validate-conditor-qualification.fsx` fails when `echelon-current` selects a
version of a consumer-declared component (`conditor-declared-components.json`)
that the latest released Conditor refuses. Its input is
`conditor compatibility --json` from that release's binary. CI downloads the
binary, checks it against `checksums.txt` and its attestation, and runs the
check after the channel is regenerated. The rule is in
`spec/rolling-upgrade-requirements.md`.

```bash
conditor compatibility --json > /tmp/compatibility.json
dotnet fsi conformance/validate-conditor-qualification.fsx /tmp/compatibility.json
```

## Capability pairing and manifest references (REG-PAIR-001)

`validate-capability-pairing.fsx` resolves the fixtures in
`examples/capability-pairing/` and requires the resolver to refuse a set that
enables a paired capability's host side without its paired side (Praxis 3.20.0
with Dokimos 0.6.0), unless the snapshot records the capability as disabled.
It also checks the capability states of the echelon-current channel.
`validate-manifest-references.fsx` fails when any record names a release
manifest that does not exist. Both are described in `spec/capability-pairing.md`.

```bash
dotnet fsi conformance/validate-capability-pairing.fsx
dotnet fsi conformance/validate-manifest-references.fsx
```

## Release metadata (REG-RU-002)

`validate-release-metadata.fsx` checks that `releasedAt` and `migrationNotes`
are declared as optional fields of `echelon.release/v2`, that the schema's
patterns accept and reject the expected values (absent fields included), and
that any release record carrying either field carries a valid value.

```bash
dotnet fsi conformance/validate-release-metadata.fsx
```

## Staleness policy (REG-RU-004)

`validate-staleness-policy.fsx` resolves `examples/staleness-policy/` and
requires the resolver to copy a profile's `stalenessPolicy` to the resolved
set unchanged, to accept a partial policy and none at all, and to refuse an
unknown field or a malformed threshold. It also checks that every
`echelon-current` resolved set carries exactly the policy the current profile
declares.

```bash
dotnet fsi conformance/validate-staleness-policy.fsx
```
