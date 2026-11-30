{{#if conversation_history}}
## CONVERSATION HISTORY
PREVIOUS TURNS (most recent first; [Turn 1] is the latest query):
{{conversation_history}}

### DECISION RULES for DataRetrieval (pick the BEST match):
1. **WRAP_PREVIOUS**: Post-processing (sort, limit, top N, count) OR filtering **within a `TOP N` (`N < 1000`) subset from `[Turn 1]`** (e.g., `"منهم / فيهم / من النتائج السابقة / from those / among them"`) → Wrap the previous `SELECT TOP N ... ORDER BY ...` inside a derived table (`SELECT * FROM (SELECT TOP N ... ORDER BY ...) AS Sub WHERE ...`). NEVER apply that filter directly to the whole base table with `ADD_CONDITION`.
2. **MODIFY_PARAMETER**: Changes ONLY a specific VALUE (month count, year, date range, number).
3. **ADD_CONDITION**: Adds a filter, condition, or column to the SAME full-table query (ONLY when `[Turn 1]` is NOT a `TOP N` (`N < 1000`) slice being narrowed down).
4. **REGENERATE**: Same topic but needs substantially different SQL.
5. **NEW**: Completely different topic → Ignore ALL history.
{{/if}}
