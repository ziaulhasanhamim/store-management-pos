# Party ledger consistency

A party statement is a view over signed account postings. Voided originals and their compensating adjustments remain part of the financial history; hiding their rows must not change the account balance. Debit/credit totals describe the complete posted history, including reversals, rather than just the visible rows.

`BalanceAfter` captures the account state when an entry was posted. It is retained as an audit snapshot and can differ from chronological running balances after backdating or date corrections. Never use the last such snapshot as a period opening, and do not rewrite these historical snapshots to force date-based totals.

For a period starting at time S, calculate opening as current balance minus every signed posting at or after S. Fold all signed postings in the requested range before applying row visibility. This also excludes transactions after the period end from its closing. All queries in one statement run within a repeatable-read transaction.

Independent supplier/customer integrity checks use opening balance minus materialized opening deltas plus all signed postings, so stale snapshots cannot hide actual net drift. Physical cash counts remain explicit anchors for cash balances; they are not interchangeable with party snapshots.

| Requirement | Regression evidence |
| --- | --- |
| Visibility changes rows only | `VoidedVisibility_ChangesRowsOnly_AndPreservesVerifiedBalance` |
| Correct November opening and closing | `NovemberStatement_RebuildsOpeningFromPostings_AndClosesAt115220` |
| Later transactions do not change prior-month closing | `NovemberClosing_ExcludesDecemberPostings` |
| Cross-period original and reversal retain their effective dates | `CrossPeriodVoid_KeepsOriginalAndReversalInTheirEffectivePeriods` |
| Empty accounts retain implicit opening funds | `EmptyStatement_PreservesImplicitOpeningWithoutAnOpeningEntry` |
| Integrity checks detect real net drift, ignoring audit-snapshot ordering | `BalanceIntegrity_DoesNotTrustStalePostingSnapshots` |
| Dhaka month boundary | `ResolveRange_LastMonthOnDecemberFirst_ReturnsAllOfNovemberInDhaka` |

Production verification uses a protected backup restored into an isolated database. Do not point integration-test reset fixtures at production. No automatic data repair, reset, artificial balancing transaction, or schema migration is part of this change.
