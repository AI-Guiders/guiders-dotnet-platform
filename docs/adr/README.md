# Architecture Decision Records — guiders-platform

**Lifecycle:** [status-lifecycle.md](./status-lifecycle.md)

**Full registry (Accepted vs Implemented audit):** [adr-registry-v1.md](./adr-registry-v1.md)

## Federation cluster (active)

| ADR | Status | Notes |
|-----|--------|-------|
| [0062](./GUIDERS-ADR-0062-ide-solution-session-orchestrator.md) | Accepted · In progress | Session graph Phase 1b–2; ports open |
| [0061](./GUIDERS-ADR-0061-language-resolver-center.md) | Accepted · In progress | LRC in CDP; F# path via FCS adapter |
| [0063](./GUIDERS-ADR-0063-anchors-federation-reincarnation.md) | Accepted | Architecture; Execution anchors partial |
| [0060](./GUIDERS-ADR-0060-platform-execution-phase-d-cockpit.md) | Accepted · Implemented | Cockpit Phase D shipped |
| [0059](./GUIDERS-ADR-0059-gdl-hyperlane.md) | Accepted · In progress | Signage + partial quarries |
| [0025](./GUIDERS-ADR-0025-language-intelligence-boundary.md) | Accepted · In progress | Migration Phase 0 |
| [0027](./GUIDERS-ADR-0027-mdlinker-doc-anchor-check.md) | Accepted | Tooling; Correspondence pilot pending |
| [0064](./GUIDERS-ADR-0064-config-gdl-quarry-family.md) | Accepted · In progress | `.config.gdl` — wiring, interpretation, contracts, Sat |
| [0065](./GUIDERS-ADR-0065-gdl-emit-operational-paths.md) | Accepted · In progress | GDL emit author vs consumer operational paths |
| [0066](./GUIDERS-ADR-0066-code-center-federation-product.md) | Accepted · Phase 0 | Multi-projection edit host; TextEngine = TextSurface v0 |
| [0067](./GUIDERS-ADR-0067-language-profile-federation-model.md) | Accepted · Phase 0 | Concept graph SSOT; SqlScript + dialect flavours (Studio) |
| [0068](./GUIDERS-ADR-0068-everything-as-code-gdl-rails.md) | Accepted · Charter | EaC on GDL declare→emit→enforce; DashSpec vs Forge quarries; cross-enrichment |
| [0070](./GUIDERS-ADR-0070-declarative-architecture-spec-and-pluggable-engines.md) | Accepted | Declarative `.arch` spec over `Language.Parse` + pluggable `engine` (`archunitnet` / direct `roslyn` API / `graphviz`·`mermaid`·`plantuml`) |
| [0071](./GUIDERS-ADR-0071-dark-cockpit-architecture-oracle-and-session-anchors.md) | Proposed | Dark Cockpit (`graph --actual`), `IdeSession` + `CodeEdit` anchors, and linear bitmask aggregation |

## Related repos

- F# modeling: [guiders-fsharp/docs/adr](https://github.com/AI-Guiders/guiders-fsharp/tree/main/docs/adr)
- CDP host: [cdp-mcp/docs/adr](https://github.com/AI-Guiders/cdp-mcp/tree/main/docs/adr)
