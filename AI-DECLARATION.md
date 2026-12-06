---
version: "0.1.2"
level: auto
processes:
  design: pair
  implementation: auto
  testing: auto
  documentation: auto
  review: pair
  deployment: copilot
---

This format is based on [AI-DECLARATION.md](https://ai-declaration.md/en/0.1.2/).

## Notes

- The owner sets the goals and makes the design decisions (license, storage, sync, rate
  model, SmartScreen), and decides when to release. Much of the design is ported from
  fauxx's human-authored design.
- AI agents write the code, tests and docs, and build and push each milestone.
- AI agents also curate data: they reviewed the top-sites allow-list (about 10,000 domains)
  for sensitive sites, on top of automated filters. The owner chose the policy.
- Each change is reviewed both by AI reviewer agents (guardrails, realism, correctness) and by
  the owner.
