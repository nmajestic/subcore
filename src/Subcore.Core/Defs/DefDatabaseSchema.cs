using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Defs;

public static class DefDatabaseSchema
{
    public const int CurrentSchemaVersion = 1;

    private const string SchemaDdl = """
        CREATE TABLE IF NOT EXISTS meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS sources (
            mod_package_id TEXT PRIMARY KEY,
            mod_name TEXT NOT NULL,
            source_kind TEXT NOT NULL,
            root_path TEXT NOT NULL,
            load_order INTEGER NOT NULL,
            content_hash TEXT NOT NULL,
            indexed_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS defs (
            key TEXT PRIMARY KEY,
            def_type TEXT NOT NULL,
            def_name TEXT,
            xml_name TEXT,
            parent_name TEXT,
            is_abstract INTEGER NOT NULL,
            class_attr TEXT,
            may_require TEXT,
            may_require_any_of TEXT,
            label TEXT,
            mod_package_id TEXT NOT NULL,
            mod_name TEXT NOT NULL,
            source_file TEXT NOT NULL,
            full_file_path TEXT NOT NULL,
            start_line INTEGER NOT NULL,
            end_line INTEGER NOT NULL,
            raw_xml TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS def_patches (
            key TEXT PRIMARY KEY,
            mod_package_id TEXT NOT NULL,
            mod_name TEXT NOT NULL,
            source_file TEXT NOT NULL,
            full_file_path TEXT NOT NULL,
            raw_xml TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS def_refs (
            source_id TEXT NOT NULL,
            source_mod TEXT NOT NULL,
            target_def_name TEXT NOT NULL,
            target_def_type TEXT,
            kind TEXT NOT NULL,
            field_path TEXT
        );

        CREATE TABLE IF NOT EXISTS language_keys (
            mod_package_id TEXT NOT NULL,
            language TEXT NOT NULL,
            kind TEXT NOT NULL,
            def_type TEXT,
            key_name TEXT NOT NULL,
            value TEXT NOT NULL,
            source_file TEXT NOT NULL,
            line INTEGER NOT NULL
        );

        CREATE INDEX IF NOT EXISTS idx_defs_def_name ON defs(def_name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_defs_type_name ON defs(def_type COLLATE NOCASE, def_name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_defs_xml_name ON defs(xml_name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_defs_parent ON defs(parent_name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_defs_label ON defs(label COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_defs_mod ON defs(mod_package_id COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_def_patches_mod ON def_patches(mod_package_id COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_def_refs_target ON def_refs(target_def_name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_def_refs_source ON def_refs(source_id);
        CREATE INDEX IF NOT EXISTS idx_def_refs_mod ON def_refs(source_mod COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_lang_mod_key ON language_keys(mod_package_id COLLATE NOCASE, key_name COLLATE NOCASE);
        """;

    public static SqliteConnection Open(string dbPath, bool readOnly = false) =>
        SqliteSchemaHelper.Open(dbPath, readOnly);

    public static void Initialize(SqliteConnection conn) =>
        SqliteSchemaHelper.Initialize(conn, SchemaDdl, CurrentSchemaVersion);

    public static void SetMeta(SqliteConnection conn, string key, string value) =>
        SqliteSchemaHelper.SetMeta(conn, key, value);

    public static string? GetMeta(SqliteConnection conn, string key) =>
        SqliteSchemaHelper.GetMeta(conn, key);

    public static void DeleteSourceData(SqliteConnection conn, string modPackageId)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentException.ThrowIfNullOrWhiteSpace(modPackageId);

        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$mod", modPackageId);

        cmd.CommandText = """
            DELETE FROM language_keys WHERE mod_package_id = $mod;

            DELETE FROM def_refs
            WHERE (source_mod = $mod AND kind != 'def_of')
               OR source_id IN (SELECT key FROM defs WHERE mod_package_id = $mod);

            DELETE FROM def_patches WHERE mod_package_id = $mod;
            DELETE FROM defs WHERE mod_package_id = $mod;
            DELETE FROM sources WHERE mod_package_id = $mod;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public static void InsertSourceBatch(
        SqliteConnection conn,
        DefSourceRow source,
        IEnumerable<RawDefRow> defs,
        IEnumerable<DefPatchFileRow> patches,
        IEnumerable<DefRefRow> refs,
        IEnumerable<LanguageKeyRow> languageKeys)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(defs);
        ArgumentNullException.ThrowIfNull(patches);
        ArgumentNullException.ThrowIfNull(refs);
        ArgumentNullException.ThrowIfNull(languageKeys);

        using var tx = conn.BeginTransaction();

        InsertSource(conn, tx, source);
        InsertDefs(conn, tx, defs);
        InsertPatches(conn, tx, patches);
        InsertRefs(conn, tx, refs);
        InsertLanguageKeys(conn, tx, languageKeys);

        tx.Commit();
    }

    public static void ReplaceDefOfRefs(SqliteConnection conn, IEnumerable<DefRefRow> defOfRefs)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(defOfRefs);

        using var tx = conn.BeginTransaction();

        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM def_refs WHERE kind = $kind;";
            del.Parameters.AddWithValue("$kind", DefRefKinds.DefOf);
            del.ExecuteNonQuery();
        }

        InsertRefs(conn, tx, defOfRefs);

        tx.Commit();
    }

    public static IReadOnlyList<DefSourceRow> ReadSources(SqliteConnection conn)
    {
        ArgumentNullException.ThrowIfNull(conn);

        var results = new List<DefSourceRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT mod_package_id, mod_name, source_kind, root_path, load_order, content_hash, indexed_at
            FROM sources
            ORDER BY load_order, mod_package_id;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new DefSourceRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture)));
        }

        return results;
    }

    public static List<RawDefRow> ReadRawDefs(SqliteConnection conn, IReadOnlySet<string>? packageIds = null)
    {
        ArgumentNullException.ThrowIfNull(conn);
        var results = new List<RawDefRow>();
        if (packageIds is { Count: 0 })
            return results;

        const string baseSql = """
            SELECT key, def_type, def_name, xml_name, parent_name, is_abstract, class_attr,
                   may_require, may_require_any_of, label, mod_package_id, mod_name,
                   source_file, full_file_path, start_line, end_line, raw_xml
            FROM defs
            """;

        if (packageIds is null)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = baseSql + ";";
            ReadRawDefsInto(cmd, results);
            return results;
        }

        var idList = packageIds.ToList();
        const int batchSize = 500;
        for (var offset = 0; offset < idList.Count; offset += batchSize)
        {
            var count = Math.Min(batchSize, idList.Count - offset);
            using var cmd = conn.CreateCommand();
            var placeholders = BuildPackageInClause(cmd, idList, offset, count);
            cmd.CommandText = $"{baseSql} WHERE mod_package_id COLLATE NOCASE IN ({placeholders});";
            ReadRawDefsInto(cmd, results);
        }

        return results;
    }

    public static List<DefPatchFileRow> ReadPatches(SqliteConnection conn, IReadOnlySet<string>? packageIds = null)
    {
        ArgumentNullException.ThrowIfNull(conn);
        var results = new List<DefPatchFileRow>();
        if (packageIds is { Count: 0 })
            return results;

        const string baseSql = """
            SELECT key, mod_package_id, mod_name, source_file, full_file_path, raw_xml
            FROM def_patches
            """;

        if (packageIds is null)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = baseSql + ";";
            ReadPatchesInto(cmd, results);
            return results;
        }

        var idList = packageIds.ToList();
        const int batchSize = 500;
        for (var offset = 0; offset < idList.Count; offset += batchSize)
        {
            var count = Math.Min(batchSize, idList.Count - offset);
            using var cmd = conn.CreateCommand();
            var placeholders = BuildPackageInClause(cmd, idList, offset, count);
            cmd.CommandText = $"{baseSql} WHERE mod_package_id COLLATE NOCASE IN ({placeholders});";
            ReadPatchesInto(cmd, results);
        }

        return results;
    }

    public static void ReadRawDefsAndPatches(
        string dbPath,
        IReadOnlySet<string>? packageIds,
        List<RawDefRow> rawDefs,
        List<DefPatchFileRow> patchFiles)
    {
        using var conn = Open(dbPath, readOnly: true);
        rawDefs.AddRange(ReadRawDefs(conn, packageIds));
        patchFiles.AddRange(ReadPatches(conn, packageIds));
    }

    private static string BuildPackageInClause(SqliteCommand cmd, List<string> ids, int offset, int count)
    {
        var names = new string[count];
        for (var i = 0; i < count; i++)
        {
            var name = $"$p{i}";
            names[i] = name;
            cmd.Parameters.AddWithValue(name, ids[offset + i]);
        }

        return string.Join(", ", names);
    }

    private static void ReadRawDefsInto(SqliteCommand cmd, List<RawDefRow> results)
    {
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new RawDefRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt32(5) != 0,
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10),
                reader.GetString(11),
                reader.GetString(12),
                reader.GetString(13),
                reader.GetInt32(14),
                reader.GetInt32(15),
                reader.GetString(16)));
        }
    }

    private static void ReadPatchesInto(SqliteCommand cmd, List<DefPatchFileRow> results)
    {
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new DefPatchFileRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5)));
        }
    }

    private static void InsertSource(SqliteConnection conn, SqliteTransaction tx, DefSourceRow source)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO sources
                (mod_package_id, mod_name, source_kind, root_path, load_order, content_hash, indexed_at)
            VALUES
                ($mod_package_id, $mod_name, $source_kind, $root_path, $load_order, $content_hash, $indexed_at);
            """;
        cmd.Parameters.AddWithValue("$mod_package_id", source.ModPackageId);
        cmd.Parameters.AddWithValue("$mod_name", source.ModName);
        cmd.Parameters.AddWithValue("$source_kind", source.SourceKind);
        cmd.Parameters.AddWithValue("$root_path", source.RootPath);
        cmd.Parameters.AddWithValue("$load_order", source.LoadOrder);
        cmd.Parameters.AddWithValue("$content_hash", source.ContentHash);
        cmd.Parameters.AddWithValue("$indexed_at", source.IndexedAt.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private static void InsertDefs(SqliteConnection conn, SqliteTransaction tx, IEnumerable<RawDefRow> defs)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO defs
                (key, def_type, def_name, xml_name, parent_name, is_abstract, class_attr,
                 may_require, may_require_any_of, label, mod_package_id, mod_name,
                 source_file, full_file_path, start_line, end_line, raw_xml)
            VALUES
                ($key, $def_type, $def_name, $xml_name, $parent_name, $is_abstract, $class_attr,
                 $may_require, $may_require_any_of, $label, $mod_package_id, $mod_name,
                 $source_file, $full_file_path, $start_line, $end_line, $raw_xml);
            """;

        var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
        var pDefType = cmd.Parameters.Add("$def_type", SqliteType.Text);
        var pDefName = cmd.Parameters.Add("$def_name", SqliteType.Text);
        var pXmlName = cmd.Parameters.Add("$xml_name", SqliteType.Text);
        var pParentName = cmd.Parameters.Add("$parent_name", SqliteType.Text);
        var pIsAbstract = cmd.Parameters.Add("$is_abstract", SqliteType.Integer);
        var pClassAttr = cmd.Parameters.Add("$class_attr", SqliteType.Text);
        var pMayRequire = cmd.Parameters.Add("$may_require", SqliteType.Text);
        var pMayRequireAnyOf = cmd.Parameters.Add("$may_require_any_of", SqliteType.Text);
        var pLabel = cmd.Parameters.Add("$label", SqliteType.Text);
        var pModPackageId = cmd.Parameters.Add("$mod_package_id", SqliteType.Text);
        var pModName = cmd.Parameters.Add("$mod_name", SqliteType.Text);
        var pSourceFile = cmd.Parameters.Add("$source_file", SqliteType.Text);
        var pFullFilePath = cmd.Parameters.Add("$full_file_path", SqliteType.Text);
        var pStartLine = cmd.Parameters.Add("$start_line", SqliteType.Integer);
        var pEndLine = cmd.Parameters.Add("$end_line", SqliteType.Integer);
        var pRawXml = cmd.Parameters.Add("$raw_xml", SqliteType.Text);
        cmd.Prepare();

        foreach (var d in defs)
        {
            pKey.Value = d.Key;
            pDefType.Value = d.DefType;
            pDefName.Value = (object?)d.DefName ?? DBNull.Value;
            pXmlName.Value = (object?)d.XmlName ?? DBNull.Value;
            pParentName.Value = (object?)d.ParentName ?? DBNull.Value;
            pIsAbstract.Value = d.IsAbstract ? 1 : 0;
            pClassAttr.Value = (object?)d.ClassAttr ?? DBNull.Value;
            pMayRequire.Value = (object?)d.MayRequire ?? DBNull.Value;
            pMayRequireAnyOf.Value = (object?)d.MayRequireAnyOf ?? DBNull.Value;
            pLabel.Value = (object?)d.Label ?? DBNull.Value;
            pModPackageId.Value = d.ModPackageId;
            pModName.Value = d.ModName;
            pSourceFile.Value = d.SourceFile;
            pFullFilePath.Value = d.FullFilePath;
            pStartLine.Value = d.StartLine;
            pEndLine.Value = d.EndLine;
            pRawXml.Value = d.RawXml;
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertPatches(SqliteConnection conn, SqliteTransaction tx, IEnumerable<DefPatchFileRow> patches)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO def_patches
                (key, mod_package_id, mod_name, source_file, full_file_path, raw_xml)
            VALUES
                ($key, $mod_package_id, $mod_name, $source_file, $full_file_path, $raw_xml);
            """;

        var pKey = cmd.Parameters.Add("$key", SqliteType.Text);
        var pModPackageId = cmd.Parameters.Add("$mod_package_id", SqliteType.Text);
        var pModName = cmd.Parameters.Add("$mod_name", SqliteType.Text);
        var pSourceFile = cmd.Parameters.Add("$source_file", SqliteType.Text);
        var pFullFilePath = cmd.Parameters.Add("$full_file_path", SqliteType.Text);
        var pRawXml = cmd.Parameters.Add("$raw_xml", SqliteType.Text);
        cmd.Prepare();

        foreach (var p in patches)
        {
            pKey.Value = p.Key;
            pModPackageId.Value = p.ModPackageId;
            pModName.Value = p.ModName;
            pSourceFile.Value = p.SourceFile;
            pFullFilePath.Value = p.FullFilePath;
            pRawXml.Value = p.RawXml;
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertRefs(SqliteConnection conn, SqliteTransaction tx, IEnumerable<DefRefRow> refs)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO def_refs
                (source_id, source_mod, target_def_name, target_def_type, kind, field_path)
            VALUES
                ($source_id, $source_mod, $target_def_name, $target_def_type, $kind, $field_path);
            """;

        var pSourceId = cmd.Parameters.Add("$source_id", SqliteType.Text);
        var pSourceMod = cmd.Parameters.Add("$source_mod", SqliteType.Text);
        var pTargetDefName = cmd.Parameters.Add("$target_def_name", SqliteType.Text);
        var pTargetDefType = cmd.Parameters.Add("$target_def_type", SqliteType.Text);
        var pKind = cmd.Parameters.Add("$kind", SqliteType.Text);
        var pFieldPath = cmd.Parameters.Add("$field_path", SqliteType.Text);
        cmd.Prepare();

        foreach (var r in refs)
        {
            pSourceId.Value = r.SourceId;
            pSourceMod.Value = r.SourceMod;
            pTargetDefName.Value = r.TargetDefName;
            pTargetDefType.Value = (object?)r.TargetDefType ?? DBNull.Value;
            pKind.Value = r.Kind;
            pFieldPath.Value = (object?)r.FieldPath ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertLanguageKeys(SqliteConnection conn, SqliteTransaction tx, IEnumerable<LanguageKeyRow> languageKeys)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO language_keys
                (mod_package_id, language, kind, def_type, key_name, value, source_file, line)
            VALUES
                ($mod_package_id, $language, $kind, $def_type, $key_name, $value, $source_file, $line);
            """;

        var pModPackageId = cmd.Parameters.Add("$mod_package_id", SqliteType.Text);
        var pLanguage = cmd.Parameters.Add("$language", SqliteType.Text);
        var pKind = cmd.Parameters.Add("$kind", SqliteType.Text);
        var pDefType = cmd.Parameters.Add("$def_type", SqliteType.Text);
        var pKeyName = cmd.Parameters.Add("$key_name", SqliteType.Text);
        var pValue = cmd.Parameters.Add("$value", SqliteType.Text);
        var pSourceFile = cmd.Parameters.Add("$source_file", SqliteType.Text);
        var pLine = cmd.Parameters.Add("$line", SqliteType.Integer);
        cmd.Prepare();

        foreach (var lk in languageKeys)
        {
            pModPackageId.Value = lk.ModPackageId;
            pLanguage.Value = lk.Language;
            pKind.Value = lk.Kind;
            pDefType.Value = (object?)lk.DefType ?? DBNull.Value;
            pKeyName.Value = lk.KeyName;
            pValue.Value = lk.Value;
            pSourceFile.Value = lk.SourceFile;
            pLine.Value = lk.Line;
            cmd.ExecuteNonQuery();
        }
    }
}
