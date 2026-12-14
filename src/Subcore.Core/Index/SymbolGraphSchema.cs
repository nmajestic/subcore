using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Index;

/// <summary>
/// SQLite connection, DDL initialization, and batched persistence helpers for the symbol graph.
/// </summary>
public static class SymbolGraphSchema
{
    public const int CurrentSchemaVersion = 1;

    private const string SchemaDdl = """
        CREATE TABLE IF NOT EXISTS meta (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS assemblies (
            name TEXT PRIMARY KEY,
            version TEXT NOT NULL,
            mvid TEXT NOT NULL,
            sha256 TEXT NOT NULL,
            path TEXT NOT NULL,
            mod_package_id TEXT,
            indexed_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS types (
            id TEXT PRIMARY KEY,
            assembly TEXT NOT NULL,
            namespace TEXT NOT NULL,
            name TEXT NOT NULL,
            full_name TEXT NOT NULL,
            kind TEXT NOT NULL,
            accessibility TEXT NOT NULL,
            is_abstract INTEGER NOT NULL,
            is_sealed INTEGER NOT NULL,
            is_static INTEGER NOT NULL,
            base_type_id TEXT,
            generic_params TEXT NOT NULL,
            declaring_type_id TEXT,
            metadata_token INTEGER NOT NULL,
            source_file TEXT,
            start_line INTEGER,
            end_line INTEGER
        );

        CREATE TABLE IF NOT EXISTS type_interfaces (
            type_id TEXT NOT NULL,
            interface_id TEXT NOT NULL,
            PRIMARY KEY (type_id, interface_id)
        );

        CREATE TABLE IF NOT EXISTS members (
            id TEXT PRIMARY KEY,
            type_id TEXT NOT NULL,
            assembly TEXT NOT NULL,
            kind TEXT NOT NULL,
            name TEXT NOT NULL,
            signature TEXT NOT NULL,
            return_type_id TEXT,
            return_type_name TEXT,
            accessibility TEXT NOT NULL,
            is_static INTEGER NOT NULL,
            is_virtual INTEGER NOT NULL,
            is_override INTEGER NOT NULL,
            is_abstract INTEGER NOT NULL,
            metadata_token INTEGER NOT NULL,
            il_hash TEXT,
            source_file TEXT,
            start_line INTEGER,
            end_line INTEGER
        );

        CREATE TABLE IF NOT EXISTS edges (
            source_id TEXT NOT NULL,
            target_id TEXT NOT NULL,
            kind TEXT NOT NULL,
            via_compiler_generated TEXT,
            PRIMARY KEY (source_id, target_id, kind)
        );

        CREATE TABLE IF NOT EXISTS attributes (
            target_id TEXT NOT NULL,
            target_kind TEXT NOT NULL,
            attribute_type_id TEXT NOT NULL,
            arguments_json TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS sequence_points (
            member_id TEXT NOT NULL,
            il_offset INTEGER NOT NULL,
            il_end_offset INTEGER NOT NULL,
            start_line INTEGER NOT NULL,
            end_line INTEGER NOT NULL,
            start_col INTEGER NOT NULL,
            end_col INTEGER NOT NULL,
            PRIMARY KEY (member_id, il_offset)
        );

        CREATE INDEX IF NOT EXISTS idx_types_name ON types(name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_types_full_name ON types(full_name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_types_namespace ON types(namespace COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_types_base ON types(base_type_id);
        CREATE INDEX IF NOT EXISTS idx_types_assembly ON types(assembly);
        CREATE INDEX IF NOT EXISTS idx_type_interfaces_iface ON type_interfaces(interface_id);
        CREATE INDEX IF NOT EXISTS idx_members_type ON members(type_id);
        CREATE INDEX IF NOT EXISTS idx_members_name ON members(name COLLATE NOCASE);
        CREATE INDEX IF NOT EXISTS idx_members_assembly ON members(assembly);
        CREATE INDEX IF NOT EXISTS idx_edges_target_kind ON edges(target_id, kind);
        CREATE INDEX IF NOT EXISTS idx_edges_source_kind ON edges(source_id, kind);
        CREATE INDEX IF NOT EXISTS idx_attributes_target ON attributes(target_id);
        CREATE INDEX IF NOT EXISTS idx_attributes_type ON attributes(attribute_type_id);
        """;

    /// <summary>
    /// Opens a SQLite connection to <paramref name="dbPath"/> with pooling disabled.
    /// In read-write mode, ensures the parent directory exists and configures WAL/NORMAL pragmas.
    /// </summary>
    public static SqliteConnection Open(string dbPath, bool readOnly = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);

        if (!readOnly)
        {
            var parentDir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        var conn = new SqliteConnection(builder.ToString());
        conn.Open();

        if (!readOnly)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY;";
            cmd.ExecuteNonQuery();
        }

        return conn;
    }

    /// <summary>Creates all tables and indexes if absent and sets <c>meta.schema_version</c>.</summary>
    public static void Initialize(SqliteConnection conn)
    {
        ArgumentNullException.ThrowIfNull(conn);

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = SchemaDdl;
            cmd.ExecuteNonQuery();
        }

        SetMeta(conn, "schema_version", CurrentSchemaVersion.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Upserts a metadata key-value pair in the <c>meta</c> table.</summary>
    public static void SetMeta(SqliteConnection conn, string key, string value)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO meta (key, value) VALUES ($key, $value);";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Reads a metadata value from the <c>meta</c> table, or null when absent.</summary>
    public static string? GetMeta(SqliteConnection conn, string key)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>
    /// Deletes all rows belonging to <paramref name="assemblyName"/> across all symbol graph tables
    /// inside a single transaction, enabling clean incremental re-indexing.
    /// </summary>
    public static void DeleteAssemblyData(SqliteConnection conn, string assemblyName)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);

        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$assembly", assemblyName);

        cmd.CommandText = """
            DELETE FROM sequence_points
            WHERE member_id IN (SELECT id FROM members WHERE assembly = $assembly);

            DELETE FROM attributes
            WHERE target_id IN (SELECT id FROM types WHERE assembly = $assembly)
               OR target_id IN (SELECT id FROM members WHERE assembly = $assembly)
               OR (target_kind = 'assembly' AND target_id = $assembly);

            DELETE FROM edges
            WHERE source_id IN (SELECT id FROM members WHERE assembly = $assembly)
               OR source_id IN (SELECT id FROM types WHERE assembly = $assembly);

            DELETE FROM type_interfaces
            WHERE type_id IN (SELECT id FROM types WHERE assembly = $assembly);

            DELETE FROM members WHERE assembly = $assembly;
            DELETE FROM types WHERE assembly = $assembly;
            DELETE FROM assemblies WHERE name = $assembly;
            """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Writes an assembly and its types, interfaces, members, edges, and attributes in a single transaction.
    /// </summary>
    public static void InsertBatch(
        SqliteConnection conn,
        AssemblyRow assembly,
        IEnumerable<TypeRow> types,
        IEnumerable<(string TypeId, string InterfaceId)> typeInterfaces,
        IEnumerable<MemberRow> members,
        IEnumerable<EdgeRow> edges,
        IEnumerable<AttributeRow> attributes)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(typeInterfaces);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(attributes);

        using var tx = conn.BeginTransaction();

        InsertAssembly(conn, tx, assembly);
        InsertTypes(conn, tx, types);
        InsertTypeInterfaces(conn, tx, typeInterfaces);
        InsertMembers(conn, tx, members);
        InsertEdges(conn, tx, edges);
        InsertAttributes(conn, tx, attributes);

        tx.Commit();
    }

    /// <summary>
    /// Updates decompiled source locations for types and members and replaces sequence points
    /// for all referenced members inside a single transaction.
    /// </summary>
    public static void UpdateSourceLocations(
        SqliteConnection conn,
        IEnumerable<(string TypeId, string SourceFile, int StartLine, int EndLine)> typeLocations,
        IEnumerable<(string MemberId, string SourceFile, int StartLine, int EndLine)> memberLocations,
        IEnumerable<SequencePointRow> sequencePoints)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(typeLocations);
        ArgumentNullException.ThrowIfNull(memberLocations);
        ArgumentNullException.ThrowIfNull(sequencePoints);

        using var tx = conn.BeginTransaction();

        using (var typeCmd = conn.CreateCommand())
        {
            typeCmd.Transaction = tx;
            typeCmd.CommandText = """
                UPDATE types
                SET source_file = $file, start_line = $start, end_line = $end
                WHERE id = $id;
                """;
            var pId = typeCmd.Parameters.Add("$id", SqliteType.Text);
            var pFile = typeCmd.Parameters.Add("$file", SqliteType.Text);
            var pStart = typeCmd.Parameters.Add("$start", SqliteType.Integer);
            var pEnd = typeCmd.Parameters.Add("$end", SqliteType.Integer);
            typeCmd.Prepare();

            foreach (var loc in typeLocations)
            {
                pId.Value = loc.TypeId;
                pFile.Value = loc.SourceFile;
                pStart.Value = loc.StartLine;
                pEnd.Value = loc.EndLine;
                typeCmd.ExecuteNonQuery();
            }
        }

        using (var memberCmd = conn.CreateCommand())
        {
            memberCmd.Transaction = tx;
            memberCmd.CommandText = """
                UPDATE members
                SET source_file = $file, start_line = $start, end_line = $end
                WHERE id = $id;
                """;
            var pId = memberCmd.Parameters.Add("$id", SqliteType.Text);
            var pFile = memberCmd.Parameters.Add("$file", SqliteType.Text);
            var pStart = memberCmd.Parameters.Add("$start", SqliteType.Integer);
            var pEnd = memberCmd.Parameters.Add("$end", SqliteType.Integer);
            memberCmd.Prepare();

            foreach (var loc in memberLocations)
            {
                pId.Value = loc.MemberId;
                pFile.Value = loc.SourceFile;
                pStart.Value = loc.StartLine;
                pEnd.Value = loc.EndLine;
                memberCmd.ExecuteNonQuery();
            }
        }

        var spList = sequencePoints as ICollection<SequencePointRow> ?? sequencePoints.ToList();
        if (spList.Count > 0)
        {
            using (var delCmd = conn.CreateCommand())
            {
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM sequence_points WHERE member_id = $member_id;";
                var pMemberId = delCmd.Parameters.Add("$member_id", SqliteType.Text);
                delCmd.Prepare();

                foreach (var memberId in spList.Select(sp => sp.MemberId).Distinct(StringComparer.Ordinal))
                {
                    pMemberId.Value = memberId;
                    delCmd.ExecuteNonQuery();
                }
            }

            using var spCmd = conn.CreateCommand();
            spCmd.Transaction = tx;
            spCmd.CommandText = """
                INSERT OR REPLACE INTO sequence_points
                    (member_id, il_offset, il_end_offset, start_line, end_line, start_col, end_col)
                VALUES
                    ($member_id, $il_offset, $il_end_offset, $start_line, $end_line, $start_col, $end_col);
                """;
            var pMember = spCmd.Parameters.Add("$member_id", SqliteType.Text);
            var pIlOffset = spCmd.Parameters.Add("$il_offset", SqliteType.Integer);
            var pIlEndOffset = spCmd.Parameters.Add("$il_end_offset", SqliteType.Integer);
            var pStartLine = spCmd.Parameters.Add("$start_line", SqliteType.Integer);
            var pEndLine = spCmd.Parameters.Add("$end_line", SqliteType.Integer);
            var pStartCol = spCmd.Parameters.Add("$start_col", SqliteType.Integer);
            var pEndCol = spCmd.Parameters.Add("$end_col", SqliteType.Integer);
            spCmd.Prepare();

            foreach (var sp in spList)
            {
                pMember.Value = sp.MemberId;
                pIlOffset.Value = sp.IlOffset;
                pIlEndOffset.Value = sp.IlEndOffset;
                pStartLine.Value = sp.StartLine;
                pEndLine.Value = sp.EndLine;
                pStartCol.Value = sp.StartCol;
                pEndCol.Value = sp.EndCol;
                spCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    private static void InsertAssembly(SqliteConnection conn, SqliteTransaction tx, AssemblyRow assembly)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO assemblies
                (name, version, mvid, sha256, path, mod_package_id, indexed_at)
            VALUES
                ($name, $version, $mvid, $sha256, $path, $mod_package_id, $indexed_at);
            """;
        cmd.Parameters.AddWithValue("$name", assembly.Name);
        cmd.Parameters.AddWithValue("$version", assembly.Version);
        cmd.Parameters.AddWithValue("$mvid", assembly.Mvid);
        cmd.Parameters.AddWithValue("$sha256", assembly.Sha256);
        cmd.Parameters.AddWithValue("$path", assembly.Path);
        cmd.Parameters.AddWithValue("$mod_package_id", (object?)assembly.ModPackageId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$indexed_at", assembly.IndexedAt.ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private static void InsertTypes(SqliteConnection conn, SqliteTransaction tx, IEnumerable<TypeRow> types)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO types
                (id, assembly, namespace, name, full_name, kind, accessibility,
                 is_abstract, is_sealed, is_static, base_type_id, generic_params,
                 declaring_type_id, metadata_token, source_file, start_line, end_line)
            VALUES
                ($id, $assembly, $namespace, $name, $full_name, $kind, $accessibility,
                 $is_abstract, $is_sealed, $is_static, $base_type_id, $generic_params,
                 $declaring_type_id, $metadata_token, $source_file, $start_line, $end_line);
            """;

        var pId = cmd.Parameters.Add("$id", SqliteType.Text);
        var pAssembly = cmd.Parameters.Add("$assembly", SqliteType.Text);
        var pNamespace = cmd.Parameters.Add("$namespace", SqliteType.Text);
        var pName = cmd.Parameters.Add("$name", SqliteType.Text);
        var pFullName = cmd.Parameters.Add("$full_name", SqliteType.Text);
        var pKind = cmd.Parameters.Add("$kind", SqliteType.Text);
        var pAccess = cmd.Parameters.Add("$accessibility", SqliteType.Text);
        var pAbstract = cmd.Parameters.Add("$is_abstract", SqliteType.Integer);
        var pSealed = cmd.Parameters.Add("$is_sealed", SqliteType.Integer);
        var pStatic = cmd.Parameters.Add("$is_static", SqliteType.Integer);
        var pBase = cmd.Parameters.Add("$base_type_id", SqliteType.Text);
        var pGeneric = cmd.Parameters.Add("$generic_params", SqliteType.Text);
        var pDeclaring = cmd.Parameters.Add("$declaring_type_id", SqliteType.Text);
        var pToken = cmd.Parameters.Add("$metadata_token", SqliteType.Integer);
        var pFile = cmd.Parameters.Add("$source_file", SqliteType.Text);
        var pStart = cmd.Parameters.Add("$start_line", SqliteType.Integer);
        var pEnd = cmd.Parameters.Add("$end_line", SqliteType.Integer);
        cmd.Prepare();

        foreach (var row in types)
        {
            pId.Value = row.Id;
            pAssembly.Value = row.Assembly;
            pNamespace.Value = row.Namespace;
            pName.Value = row.Name;
            pFullName.Value = row.FullName;
            pKind.Value = row.Kind;
            pAccess.Value = row.Accessibility;
            pAbstract.Value = row.IsAbstract ? 1 : 0;
            pSealed.Value = row.IsSealed ? 1 : 0;
            pStatic.Value = row.IsStatic ? 1 : 0;
            pBase.Value = (object?)row.BaseTypeId ?? DBNull.Value;
            pGeneric.Value = row.GenericParamsJson;
            pDeclaring.Value = (object?)row.DeclaringTypeId ?? DBNull.Value;
            pToken.Value = row.MetadataToken;
            pFile.Value = (object?)row.SourceFile ?? DBNull.Value;
            pStart.Value = (object?)row.StartLine ?? DBNull.Value;
            pEnd.Value = (object?)row.EndLine ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertTypeInterfaces(
        SqliteConnection conn,
        SqliteTransaction tx,
        IEnumerable<(string TypeId, string InterfaceId)> typeInterfaces)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR IGNORE INTO type_interfaces (type_id, interface_id) VALUES ($type_id, $interface_id);";
        var pType = cmd.Parameters.Add("$type_id", SqliteType.Text);
        var pIface = cmd.Parameters.Add("$interface_id", SqliteType.Text);
        cmd.Prepare();

        foreach (var (typeId, interfaceId) in typeInterfaces)
        {
            pType.Value = typeId;
            pIface.Value = interfaceId;
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertMembers(SqliteConnection conn, SqliteTransaction tx, IEnumerable<MemberRow> members)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR REPLACE INTO members
                (id, type_id, assembly, kind, name, signature, return_type_id, return_type_name,
                 accessibility, is_static, is_virtual, is_override, is_abstract, metadata_token,
                 il_hash, source_file, start_line, end_line)
            VALUES
                ($id, $type_id, $assembly, $kind, $name, $signature, $return_type_id, $return_type_name,
                 $accessibility, $is_static, $is_virtual, $is_override, $is_abstract, $metadata_token,
                 $il_hash, $source_file, $start_line, $end_line);
            """;

        var pId = cmd.Parameters.Add("$id", SqliteType.Text);
        var pTypeId = cmd.Parameters.Add("$type_id", SqliteType.Text);
        var pAssembly = cmd.Parameters.Add("$assembly", SqliteType.Text);
        var pKind = cmd.Parameters.Add("$kind", SqliteType.Text);
        var pName = cmd.Parameters.Add("$name", SqliteType.Text);
        var pSig = cmd.Parameters.Add("$signature", SqliteType.Text);
        var pRetId = cmd.Parameters.Add("$return_type_id", SqliteType.Text);
        var pRetName = cmd.Parameters.Add("$return_type_name", SqliteType.Text);
        var pAccess = cmd.Parameters.Add("$accessibility", SqliteType.Text);
        var pStatic = cmd.Parameters.Add("$is_static", SqliteType.Integer);
        var pVirtual = cmd.Parameters.Add("$is_virtual", SqliteType.Integer);
        var pOverride = cmd.Parameters.Add("$is_override", SqliteType.Integer);
        var pAbstract = cmd.Parameters.Add("$is_abstract", SqliteType.Integer);
        var pToken = cmd.Parameters.Add("$metadata_token", SqliteType.Integer);
        var pIlHash = cmd.Parameters.Add("$il_hash", SqliteType.Text);
        var pFile = cmd.Parameters.Add("$source_file", SqliteType.Text);
        var pStart = cmd.Parameters.Add("$start_line", SqliteType.Integer);
        var pEnd = cmd.Parameters.Add("$end_line", SqliteType.Integer);
        cmd.Prepare();

        foreach (var row in members)
        {
            pId.Value = row.Id;
            pTypeId.Value = row.TypeId;
            pAssembly.Value = row.Assembly;
            pKind.Value = row.Kind;
            pName.Value = row.Name;
            pSig.Value = row.Signature;
            pRetId.Value = (object?)row.ReturnTypeId ?? DBNull.Value;
            pRetName.Value = (object?)row.ReturnTypeName ?? DBNull.Value;
            pAccess.Value = row.Accessibility;
            pStatic.Value = row.IsStatic ? 1 : 0;
            pVirtual.Value = row.IsVirtual ? 1 : 0;
            pOverride.Value = row.IsOverride ? 1 : 0;
            pAbstract.Value = row.IsAbstract ? 1 : 0;
            pToken.Value = row.MetadataToken;
            pIlHash.Value = (object?)row.IlHash ?? DBNull.Value;
            pFile.Value = (object?)row.SourceFile ?? DBNull.Value;
            pStart.Value = (object?)row.StartLine ?? DBNull.Value;
            pEnd.Value = (object?)row.EndLine ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertEdges(SqliteConnection conn, SqliteTransaction tx, IEnumerable<EdgeRow> edges)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT OR IGNORE INTO edges (source_id, target_id, kind, via_compiler_generated)
            VALUES ($source_id, $target_id, $kind, $via);
            """;

        var pSource = cmd.Parameters.Add("$source_id", SqliteType.Text);
        var pTarget = cmd.Parameters.Add("$target_id", SqliteType.Text);
        var pKind = cmd.Parameters.Add("$kind", SqliteType.Text);
        var pVia = cmd.Parameters.Add("$via", SqliteType.Text);
        cmd.Prepare();

        foreach (var row in edges)
        {
            pSource.Value = row.SourceId;
            pTarget.Value = row.TargetId;
            pKind.Value = row.Kind;
            pVia.Value = (object?)row.ViaCompilerGenerated ?? DBNull.Value;
            cmd.ExecuteNonQuery();
        }
    }

    private static void InsertAttributes(SqliteConnection conn, SqliteTransaction tx, IEnumerable<AttributeRow> attributes)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO attributes (target_id, target_kind, attribute_type_id, arguments_json)
            VALUES ($target_id, $target_kind, $attribute_type_id, $arguments_json);
            """;

        var pTarget = cmd.Parameters.Add("$target_id", SqliteType.Text);
        var pKind = cmd.Parameters.Add("$target_kind", SqliteType.Text);
        var pAttr = cmd.Parameters.Add("$attribute_type_id", SqliteType.Text);
        var pArgs = cmd.Parameters.Add("$arguments_json", SqliteType.Text);
        cmd.Prepare();

        foreach (var row in attributes)
        {
            pTarget.Value = row.TargetId;
            pKind.Value = row.TargetKind;
            pAttr.Value = row.AttributeTypeId;
            pArgs.Value = row.ArgumentsJson;
            cmd.ExecuteNonQuery();
        }
    }
}
