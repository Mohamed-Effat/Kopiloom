# 0001. PolyForm Noncommercial license

- Date: 2026-12-22
- Status: Accepted

## Context

The owner wants the source public but does not want anyone to sell Kopiloom or use it commercially.
GPL-3.0 was the first choice, as for Co-op Warrior, but it allows commercial use and resale as long as
the source is shared. Its section 7 also lets anyone who receives the software remove an added
"no commercial use" term, so GPL-3.0 plus such a term does not work either.

## Decision

`LICENSE.md` is the PolyForm Noncommercial License 1.0.0, unchanged, with a `Required Notice:` line naming
the owner. Anyone may use, change and share Kopiloom for noncommercial purposes: personal use, hobby use,
charities, schools, public research and government. Commercial use needs a separate license from the
owner, who keeps all rights and can grant one.

## Alternatives considered

- GPL-3.0: open source, but commercial copies are allowed.
- MIT: allows everything, including closed-source commercial copies.
- Creative Commons BY-NC: has a noncommercial term but is written for creative works, not software, and
  has no patent terms.

## Consequences

- Kopiloom is "source-available", not "open source" by the OSI definition, so some package catalogs and
  distributions will not list it.
- Using Kopiloom for work at a company counts as commercial use and is not covered.
- Contributions from other people would need their agreement to these terms (or a contributor agreement)
  before they are merged, so the owner can still license the whole app commercially.
- The libraries Kopiloom ships (Windows App SDK, Velopack, Microsoft.Data.Sqlite, SQLitePCLRaw, SQLite,
  System.IO.Hashing) keep their own licenses; their notices ship in `THIRD-PARTY-NOTICES.txt`, which
  Milestone 6 adds with the installer.
- The license covers copyright, not the name. Stopping others from using the name "Kopiloom" would need a
  trademark.
