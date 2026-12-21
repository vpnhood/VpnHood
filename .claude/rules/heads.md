---
paths:
  - "src/apps/**"
---

## Heads

A head gives the app its options and its content, never business or wiring
([implementation rule 27](../../docs/implementation-rules.md)):

- **What a head holds:** data (ids, keys, settings, colours, a feature on or off), content it packs (its icon, its
  store's files, a film, a settings file), and instances a library's package makes for it.
- **What it never holds:** a class with behaviour (an ad provider, a tracker, a service), a choice between
  implementations (a film where packed, else a page; a TV, else a phone), a reach into the UI's pages or another
  layer's inside, and a start, a subscription or a call order of a library's.
- **Before adding code to a head:** put it in the library, behind an option the head sets. The check is a second head:
  another store's, a fork, the template. It must get the feature by setting the same option, copying no code.
