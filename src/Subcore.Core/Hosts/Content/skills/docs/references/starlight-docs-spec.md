# Starlight Mod Docs Specification

Enforced by `ModDocsService`.

## Required Files & Directory Layout

- `docs/` must exist at the mod root.
- `docs/index.md` (or `docs/index.mdx`) is required.
- Additional pages belong under `docs/guides/`, `docs/api/`, or other subdirectories inside `docs/`.

## Frontmatter & Heading Rules

Every `.md` and `.mdx` file under `docs/` must start with YAML frontmatter (`---` ... `---`) containing:

- `title` (required, non-empty string)
- `description` (required, non-empty string)
- `sidebar` (optional Starlight sidebar config, e.g. `order` or `label`)

Body rules:

- No top-level `# ` H1 heading outside fenced code blocks (`duplicate_h1` error), because Starlight renders `title` as the page H1.

## Link & Asset Resolution

- External URIs (`https://`, etc.) and same-page `#anchors` are allowed.
- Relative markdown links and image paths (`![]()`) are resolved relative to the current file and must stay inside `docs/`.
- Links may omit `.md`/`.mdx` extensions or target a directory containing `index.md`/`index.mdx`.
- Missing targets or paths escaping `docs/` fail with `broken_link` or `broken_asset`.

## Metadata Markers (`About.xml` Sync)

Optional marker comments anywhere in a doc body are automatically refreshed from `About/About.xml`:

```markdown
<!-- subcore:meta:start -->
- **Mod:** Example Mod
- **Package ID:** `author.examplemod`
- **Version:** 1.0.0
- **Supported Versions:** 1.7
<!-- subcore:meta:end -->
```

In `--check` mode (`CheckOnly: true`), out-of-date markers fail with `stale_metadata`. Unclosed markers fail with `unclosed_meta_marker`.

## Slug, Site Path & Modes

- **Slug:** Read from `subcore.json` (`"docs_slug"` or `"docsSlug"`), or derived by kebab-casing the mod name from `About/About.xml`.
- **Sync target:** `<docs_site_path>/src/content/docs/<slug>/`. Stale files in the target directory are removed on sync. If `astro.config.*` does not mention `<slug>`, an `unregistered_slug` warning is emitted.
- **`--check`:** Validates docs, markers, and sync state without writing files.
- **`--all`:** Processes every mod repository under `projects_dir` that has a `docs/` directory.
