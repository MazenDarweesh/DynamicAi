{{#if conversation_history}}
## CONVERSATION HISTORY
PREVIOUS TURNS (most recent first; [Turn 1] is the latest query):
{{conversation_history}}

### DECISION RULES for DataRetrieval (pick the BEST match and ALWAYS populate `"history_action"` with the chosen rule — `WRAP_PREVIOUS`, `MODIFY_PARAMETER`, `ADD_CONDITION`, `REGENERATE`, or `STANDALONE` for `NEW`):
1. **WRAP_PREVIOUS**: Post-processing (sort, limit, top N, count) OR filtering **within a `TOP N` (`N < 1000`) subset from `[Turn 1]`** (e.g., `"منهم / فيهم / من النتائج السابقة / from those / among them"`) → Wrap the previous `SELECT TOP N ... ORDER BY ...` inside a derived table (`SELECT * FROM (SELECT TOP N ... ORDER BY ...) AS Sub WHERE ...`). NEVER apply that filter directly to the whole base table with `ADD_CONDITION`.
   - CRITICAL: Post-processing (`رتبهم`, `كم عددهم؟`, `أكبر N منهم`) applies to **`[Turn 1]`** (the active dataset), whether `[Turn 1]` has `TOP N` (`N < 1000`) or is a filtered query without `TOP N` (e.g., `WHERE TM.SName LIKE N'%حسين%'`). NEVER skip `[Turn 1]` to wrap an older turn `[Turn 2]`/`[Turn 3]` just because the older turn has `TOP N`.
   - CRITICAL: When wrapping a previous TOP N query inside AS Sub, you MUST preserve its inner ORDER BY clause (e.g. ORDER BY TM.POID DESC) inside Sub. If [Turn 1] is a COUNT(*) summary query and the user asks to filter/sort/slice rows ("منهم / أكبر 3 / رتبهم"), wrap the row-level query from [Turn 2] (with its inner ORDER BY) instead of COUNT(*).
2. **MODIFY_PARAMETER**: Changes ONLY a specific VALUE (month count, year, date range, number).
3. **ADD_CONDITION**: Adds a filter, condition, or column to the SAME full-table query (ONLY when `[Turn 1]` is NOT a `TOP N` (`N < 1000`) slice being narrowed down).
4. **REGENERATE**: Same topic but needs substantially different SQL.
   - CRITICAL: When transforming [Turn 1] into an aggregation or top-N summary (e.g., "خليها لأعلى 5 موردين بس"), you MUST carry over and preserve all active WHERE filter conditions from [Turn 1] (such as date ranges like TM.PODate >= '...' AND TM.PODate < '...', supplier/customer filters, or status filters) unless the user explicitly asks to replace them.
5. **NEW** (`"history_action": "STANDALONE"`): Completely different topic → Ignore ALL history.
6. **AMBIGUOUS REFERENCE**: If the question is only a vague reference with no stated subject or value (e.g. طب اللي قبله, والتاني, نفس الحاجة) and it is NOT obvious which prior value/period/filter it points to, do NOT guess — ask a short clarification question instead of generating SQL.
{{/if}}
