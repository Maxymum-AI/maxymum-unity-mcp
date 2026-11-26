---
name: localize-strings
description: Inspect and edit locales and string-table collections (com.unity.localization)
---

Explore and edit the Unity Localization (com.unity.localization) setup using MCP tools. $ARGUMENTS

## Prerequisites

- The com.unity.localization package must be installed. Tools return `MissingPackage` otherwise.
- Reading needs at least one Locale asset and one StringTableCollection; the editing tools below create them.

## Workflow (read-only inspection)

1. **List configured locales**:
   - `localization_list_locales` — every Locale asset (e.g. `en`, `fr-FR`, `ja`).
   - If only one locale is present, the project is monolingual today.

2. **List string-table collections**:
   - `localization_list_string_tables` — each StringTableCollection (UI text, item names, etc.).

3. **Inspect entries**:
   - `localization_get_strings` with the collection asset path or its `TableCollectionName`.
   - Returns each entry's `key` plus its value in every locale.
   - Paged: `totalCount`/`truncated` say whether more exist; `offset`/`limit` walk them.

## Common questions this skill answers

- "What locales does the project support?" → `localization_list_locales`.
- "Where's this string in the UI defined?" → `localization_get_strings` on the relevant table; grep the `key`.
- "Is this string translated for all locales?" → look for empty `values[<code>]` entries.

## Editing

- `localization_add_locale` with a culture code (`fr`, `pt-BR`) creates the Locale asset and registers it.
- `localization_create_string_table` creates a collection (shared keys plus one table per project locale).
- `localization_set_string` sets a key's text in one locale; a missing key is added, and a locale whose table is missing gets one.
- `localization_remove_key` removes a key and its text in every locale.

All four ask for approval. Set every locale's text for a new key, then check with `localization_get_strings` that no `values[<code>]` is empty.

## Tips

- Keys are typically stable identifiers (`UI/MainMenu/Play`); values are the localized text.
- `Smart Strings` (parameterized text) live in the same entries — `{0}` placeholders are evaluated at runtime via the Localization runtime.
- For *script-driven* string lookups (`LocalizedString`), use `reflection_find_types_with_attribute` to locate fields decorated with `LocalizedStringAttribute` or similar.
