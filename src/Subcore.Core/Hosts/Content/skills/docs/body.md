# Authoring and Syncing Starlight Mod Docs

Keep mod documentation standardized under `docs/` so it validates cleanly and syncs directly to an Astro Starlight site.

## Structure & Authoring

- Maintain `docs/index.md` (required) plus topic pages under `docs/guides/` and `docs/api/`.
- Every `.md`/`.mdx` page must start with YAML frontmatter containing non-empty `title` and `description` (and optional `sidebar` metadata).
- Do not add a duplicate `# Heading` in the body. Starlight renders `title` as the page H1.
- Keep all relative links and image references inside `docs/`.
- Configure `docs_slug` in `subcore.json` if the Starlight URL slug differs from the kebab-cased mod name.

## Validate and Sync

1. **Validate locally first:** Call `subcore_verify(action="docs_check", mod="<path>")` (checks frontmatter, duplicate H1s, broken links/assets, and stale metadata markers without modifying files).
2. **Sync to Starlight & refresh metadata:** Call `subcore_project(action="docs_sync", mod="<path>")` (or `subcore docs`) to update `<!-- subcore:meta:start -->` blocks from `About/About.xml` and mirror `docs/` to the configured Starlight site.

## Reference

For exact frontmatter fields, `subcore.json` `docs_slug`, `docs_site_path`, `About.xml` marker comments, and `--check` / `--all` behavior, read [references/starlight-docs-spec.md](./references/starlight-docs-spec.md).
