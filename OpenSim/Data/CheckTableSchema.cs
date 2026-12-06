/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using log4net;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSim.Data
{
    public class CheckTableSchema
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// Get all the existing tables from the database
        /// </summary>
        /// <param name="conn"></param>
        /// <returns></returns>
        private static string[] GetPossibleTables(DbConnection conn)
        {
            string dbType = Migration.GetDBType(conn);
            string query =
                dbType.Equals("MySQL") ? "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE = 'BASE TABLE' AND TABLE_SCHEMA = '"
                                + conn.Database + "' ;" :
                dbType.Equals("SQLite") ? "SELECT name FROM sqlite_master WHERE type='table';" :
                dbType.Equals("PGSQL") ? "SELECT tablename FROM pg_catalog.pg_tables;" :
                null;

            using DbCommand cmd = conn.CreateCommand();

            cmd.CommandTimeout = 0;
            cmd.CommandText = query;

            using DbDataReader reader = cmd.ExecuteReader();
            List<string> tables = [];
            while (reader.Read())
            {
                tables.Add(reader.GetString(0));
            }
            if (tables.Count > 0)
                return [.. tables];

            return null;
        }

        /// <summary>
        /// Perform a check of all tables of a given migration type
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="dbType"></param>
        /// <param name="type"></param>
        /// <returns></returns>
        public static bool Check(DbConnection conn, string dbType, string type, bool logOut = false)
        {
            Regex versionRegex = new(@"_(\d+)\.schema$");
            string basePath = Path.GetDirectoryName(Assembly.GetEntryAssembly().Location);
            string[] tables = GetPossibleTables(conn);

            List<string> tablesToCheck = Migration.TypeToTables(dbType, type);
            if (tablesToCheck.Count > 0)
            {
                if (tables is not null)
                {
                    foreach (string table in tables)
                    {
                        if (tablesToCheck.Contains(table, StringComparer.InvariantCultureIgnoreCase))
                        {
                            //m_log.DebugFormat("[MIGRATIONS CHECK]: {0} table being checked...", table);
                            List<string> schemas = Migration.GetSchemaFiles(basePath, dbType, table);

                            // Sort them by version number
                            schemas = [.. schemas.OrderBy(x => int.Parse(versionRegex.Match(x).Groups[1].Value))];

                            // Latest is one we ultimately need to check against here
                            string filePath = Path.Combine(basePath, "Migrations", dbType, schemas.Last());

                            if (!PerformTableCheck(conn, table, filePath, logOut))
                            {
                                m_log.DebugFormat("[MIGRATIONS CHECK]: {0} table schema checks failed!", table);
                                return false;
                            }

                            m_log.DebugFormat("[MIGRATIONS CHECK]: {0} table schema checks passed!", table);
                        }
                    }
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Find the version of the table based on its design
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="dbtype"></param>
        /// <param name="table"></param>
        /// <returns></returns>
        public static int GetTableSchemaVersion(DbConnection conn, string dbType, string table, bool logOut = false)
        {
            Regex versionRegex = new(@"_(\d+)\.schema$");
            int version = 0;

            string basePath = Path.GetDirectoryName(Assembly.GetEntryAssembly().Location);
            List<string> schemas = Migration.GetSchemaFiles(basePath, dbType, table);

            // Sort them by version number
            schemas = [.. schemas.OrderBy(x => int.Parse(versionRegex.Match(x).Groups[1].Value))];

            m_log.DebugFormat("[MIGRATIONS CHECK]: {0} has {1} table schema versions, latest {2}",
                table, schemas.Count.ToString(), schemas.Last().ToString());

            foreach (string schema in schemas)
            {
                //m_log.InfoFormat("[MIGRATIONS CHECK]: Table {0} check against {1}", table, schema);
                if (schema.Contains(dbType) && schema.Contains(table, StringComparison.CurrentCultureIgnoreCase))
                {
                    string schemafile = Path.Combine(basePath, "Migrations", dbType, schema);
                    if (!File.Exists(schemafile))
                        throw new Exception("Could not find schema file " + schemafile + " Please check Migrations folder!");
                    else
                    {
                        if (PerformTableCheck(conn, table, schemafile, logOut))
                        {
                            //m_log.DebugFormat("[MIGRATIONS CHECK]: Version detected!");
                            if (int.TryParse(versionRegex.Match(schema).Groups[1].Value, out version))
                            {
                                //m_log.DebugFormat("[MIGRATIONS CHECK]: Version is {0}!", version.ToString());
                                return version;
                            }
                            else
                                m_log.DebugFormat("[MIGRATIONS CHECK]: Version could not be detected, is the schema filename correct?");
                        }
                    }
                }
            }

            if (version.Equals(0))
                m_log.WarnFormat("[MIGRATIONS CHECK]: Table {0} version detected as 0, not normal!", table);

            return version;
        }

        /// <summary>
        /// Helper functions for sqlite weird way of storing index information
        /// </summary>
        static readonly HashSet<string> ConstraintStarters = new(StringComparer.OrdinalIgnoreCase)
        {
            "PRIMARY", "UNIQUE", "CHECK", "FOREIGN", "CONSTRAINT"
        };
        
        static List<string> Tokenize(string sql)
        {
            var tokens = new List<string>();
            var sb = new StringBuilder();
        
            foreach (char c in sql)
            {
                if (char.IsWhiteSpace(c) || c == '(' || c == ')' || c == ',')
                {
                    if (sb.Length > 0)
                    {
                        tokens.Add(sb.ToString());
                        sb.Clear();
                    }
                    if (c == '(' || c == ')' || c == ',')
                        tokens.Add(c.ToString());
                }
                else sb.Append(c);
            }
        
            if (sb.Length > 0)
                tokens.Add(sb.ToString());
        
            return tokens;
        }

        // Similar enough for now to use both
        private static bool SQLite_ParseSchemaFile(string table, string filePath,
            ref List<Dictionary<string, string>> csvData, ref List<string[]> indexes, ref string charset, ref string[] extra)
        {
            return MySQL_ParseSchemaFile(table, filePath, ref csvData, ref indexes, ref charset, ref extra);
        }

        /// <summary>
        /// Parse schema file for comparison
        /// </summary>
        /// <param name="table"></param>
        /// <param name="filePath"></param>
        /// <param name="csvData"></param>
        /// <param name="indexes"></param>
        /// <param name="charset"></param>
        /// <returns></returns>
        private static bool MySQL_ParseSchemaFile(string table, string filePath,
            ref List<Dictionary<string, string>> csvData, ref List<string[]> indexes, ref string charset, ref string[] extra)
        {
            if (File.Exists(filePath))
            {
                try
                {
                    string[] lines = File.ReadAllLines(filePath);
                    List<string> columnNames = [];

                    // Find the structure information first
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("#STRUCT"))
                        {
                            columnNames.AddRange(lines[i].Split(',')[1..7]);
                        }
                    }

                    // Run through again and build the data
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("INDEX"))
                        {
                            // Checking indexes to make sure all keys are set
                            string[] indexParts = lines[i].Split(",");

                            string indexUnique = indexParts[1];
                            string indexName = indexParts[2];
                            string indexField = indexParts[3];
                            string conflict = (indexParts.Length == 5) ? indexParts[4] : string.Empty;
                            string[] indexFields = indexField.Contains('|') ? indexField.Split('|') : new string[] { indexField };

                            int ordinal = 1;

                            if (indexFields.Length > 1)
                            {
                                foreach (string field in indexFields)
                                {
                                    indexes.Add([indexUnique, indexName, ordinal.ToString(), field, conflict]);
                                    ordinal++;
                                }
                            }
                            else
                                indexes.Add([indexUnique, indexName, "1", indexFields[0], conflict]);
                        }
                        else if (lines[i].StartsWith("CHARSET"))
                        {
                            // Checking table charset
                            charset = lines[i].Split(",")[1];

                        }
                        else if (lines[i].StartsWith("EXTRA"))
                        {
                            extra = lines[i].Split(",");
                        }
                        else if (!lines[i].StartsWith("#"))
                        {
                            string[] values = Migration.ParseCsvLine(lines[i]);
                            if (values is not null)
                            {
                                // Create a dictionary to store the row data
                                Dictionary<string, string> row = [];

                                // Map each value to its corresponding column name
                                for (int j = 0; j < columnNames.Count; j++)
                                {
                                    row.Add(columnNames[j], values[j]);
                                }
                                csvData.Add(row);
                            }
                        }
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not parse schema file for {0} {1} {2}", table, filePath, ex.Message);
                    return false;
                }
            }
            else
            {
                m_log.ErrorFormat("[MIGRATIONS CHECK]: File not found {0}", filePath);
                return false;
            }
        }

        /// <summary>
        /// Parse schema file for comparison, specifically for postgres, because it is a mess
        /// </summary>
        /// <param name="table"></param>
        /// <param name="filePath"></param>
        /// <param name="csvData"></param>
        /// <param name="indexes"></param>
        /// <param name="charset"></param>
        /// <returns></returns>
        private static bool PGSQL_ParseSchemaFile(string table, string filePath,
            ref List<Dictionary<string, string>> csvData, ref List<string[]> indexes, ref string charset, ref List<string[]> sequences)
        {
            if (File.Exists(filePath))
            {
                try
                {
                    string[] lines = File.ReadAllLines(filePath);
                    List<string> columnNames = [];

                    // Find the structure information first
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("#STRUCT"))
                        {
                            columnNames.AddRange(lines[i].Split(',')[1..9]);
                        }
                    }

                    // Run through again and build the data
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("INDEX"))
                        {
                            // Checking indexes to make sure all keys are set
                            string[] indexParts = lines[i].Split(",");

                            string indexUnique = indexParts[1];
                            string indexName = indexParts[2];
                            string indexType = indexParts[3];
                            string indexField = indexParts[4];
                            string[] indexFields = indexField.Contains('|') ? indexField.Split('|') : new string[] { indexField };

                            int ordinal = 1;

                            if (indexFields.Length > 1)
                            {
                                foreach (string field in indexFields)
                                {
                                    indexes.Add([indexUnique, indexName, ordinal.ToString(), field]);
                                    ordinal++;
                                }
                            }
                            else
                                indexes.Add([indexUnique, indexName, "1", indexFields[0]]);
                        }
                        else if (lines[i].StartsWith("SEQUENCE"))
                        {
                            string[] sequenceParts = lines[i].Split(",");

                            string sequenceName = sequenceParts[1];
                            string sequenceStart = sequenceParts[2];
                            string sequenceMin = sequenceParts[3];
                            string sequenceMax = sequenceParts[4];
                            string sequenceInc = sequenceParts[5];

                            sequences.Add([sequenceName, sequenceStart, sequenceMin, sequenceMax, sequenceInc]);
                        }
                        else if (lines[i].StartsWith("CHARSET"))
                        {
                            // Checking table charset
                            charset = lines[i].Split(",")[1];

                        }
                        else if (!lines[i].StartsWith("#"))
                        {
                            string[] values = Migration.ParseCsvLine(lines[i]);
                            if (values is not null)
                            {
                                // Create a dictionary to store the row data
                                Dictionary<string, string> row = [];

                                // Map each value to its corresponding column name
                                for (int j = 0; j < columnNames.Count; j++)
                                {
                                    row.Add(columnNames[j], values[j]);
                                }
                                csvData.Add(row);
                            }
                        }
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not parse schema file for {0} {1} {2}", table, filePath, ex.Message);
                    return false;
                }
            }
            else
            {
                m_log.ErrorFormat("[MIGRATIONS CHECK]: File not found {0}", filePath);
                return false;
            }
        }

        public static bool PerformTableCheck(DbConnection conn, string table, string filePath, bool logOut = false)
        {
            // Need to perform different routines based on the database used, because they use different commands
            string dbType = Migration.GetDBType(conn);

            return dbType.Equals("MySQL") ? MySQL_PerformTableCheck(conn, table, filePath, logOut) : 
                dbType.Equals("SQLite") ? SQLite_PerformTableCheck(conn, table, filePath, logOut) :
                dbType.Equals("PGSQL") ? PGSQL_PerformTableCheck(conn, table, filePath, logOut) : false;
        }

        /// <summary>
        /// Perform a single table check against a given schema file, option log output
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="table"></param>
        /// <param name="filePath"></param>
        /// <param name="logOut"></param>
        /// <returns></returns>
        public static bool SQLite_PerformTableCheck(DbConnection conn, string table, string filePath, bool logOut = false)
        {
            List<Dictionary<string, string>> csvData = [];
            List<string[]> indexes = [];
            string[] extra = [];
            string charset = "";

            if (logOut)
                m_log.DebugFormat("[MIGRATIONS CHECK]: {0} ", filePath);

            if (SQLite_ParseSchemaFile(table, filePath, ref csvData, ref indexes, ref charset, ref extra))
            {
                // Check table structure
                using (DbCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "PRAGMA table_info('" + table + "');";

                    List<Dictionary<string, string>> csvRow = [];

                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            string type = reader.GetValue(2).ToString();

                            string charMaxLength = string.Empty;
                            if (type.Contains("(") && type.Contains(")"))
                            {
                                charMaxLength = type.Substring(type.IndexOf("(") + 1,type.IndexOf(")") - (type.IndexOf("(") + 1));
                            }

                            csvRow.Add(
                            new Dictionary<string, string>
                            {
                                 { "column_name", reader.GetValue(1).ToString() },
                                 { "data_type", type.Contains("(") ? type.Substring(0, type.IndexOf("(")) : type },
                                 { "character_maximum_length", charMaxLength },
                                 { "is_nullable", reader.GetValue(3).ToString() == "1" ? "NO" : "YES" },
                                 { "column_default", reader.GetValue(4).ToString() },
                                 { "column_key", reader.GetValue(5).ToString() == "1" ? "PRI" : "" }
                            });
                        }
                        reader.Close();
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table schema from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    if (csvRow.Count < 1)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not contain any rows, expected {1}",
                                            table, csvData.Count.ToString());
                        return false;
                    }

                    if (!csvData.Count.Equals(csvRow.Count))
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} row count does not match {1}",
                                            table, csvData.Count.ToString());
                        return false;
                    }

                    int ordinal = 0;
                    bool isEqual = true;
                    for (; ordinal < csvData.Count; ordinal++)
                    {
                        Dictionary<string, string> entry = csvData[ordinal];

                        foreach (KeyValuePair<string, string> row in entry)
                        {
                            if (csvRow[ordinal].TryGetValue(row.Key, out string value))
                            {
                                if (row.Key.ToString().Equals("data_type"))
                                {
                                    if (!entry[row.Key].Equals(value, StringComparison.CurrentCultureIgnoreCase))
                                    {
                                        isEqual = false;
                                        break;
                                    }
                                }
                                else if (!entry[row.Key].Equals(value))
                                {
                                    isEqual = false;
                                    break;
                                }
                            }
                        }
                        if (!isEqual)
                            break;
                    }

                    if (!isEqual)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema at position {1} should be:\n{2}\nGot:\n{3}",
                                            table, ordinal.ToString(), string.Join(" ", new List<string>(csvData[ordinal].Values)), string.Join(" ", new List<string>(csvRow[ordinal].Values)));
                        return false;
                    }
                }

                List<string[]> presentIndexes = [];

                // Check table indexes, sqlite mess incoming
                try
                {
                    // Looking for primary keys first
                    using (DbCommand cmd = conn.CreateCommand())
                    {
                        cmd.CommandTimeout = 0;
                        cmd.CommandText = "PRAGMA table_info('" + table + "');";

                        List<string> primaryKeyColumns = [];

                        using (DbDataReader tableInfoReader = cmd.ExecuteReader())
                        {
                            while (tableInfoReader.Read())
                            {
                                // Include all columns with pk > 0
                                if (Convert.ToInt32(tableInfoReader.GetValue(5)) > 0)
                                {
                                    primaryKeyColumns.Add(tableInfoReader.GetValue(1).ToString());
                                    presentIndexes.Add([
                                        "0",
                                        "PRIMARY",
                                        tableInfoReader.GetValue(5).ToString(),
                                        tableInfoReader.GetValue(1).ToString(),
                                        string.Empty
                                    ]);
                                }
                            }
                        }

                        // Looking for non primary indexes
                        Dictionary<string, string> foundIndexes = [];

                        using (DbCommand cmd2 = conn.CreateCommand())
                        {
                            cmd2.CommandTimeout = 0;
                            cmd2.CommandText = "PRAGMA index_list('" + table + "');";

                            using (DbDataReader indexListReader = cmd2.ExecuteReader())
                            {
                                while (indexListReader.Read())
                                {
                                    foundIndexes.Add(indexListReader.GetValue(1).ToString(), indexListReader.GetValue(2).ToString());
                                }
                            }

                            // Fetching specific index information
                            foreach (KeyValuePair<string, string> index in foundIndexes)
                            {
                                using (DbCommand cmd3 = conn.CreateCommand())
                                {
                                    cmd3.CommandTimeout = 0;
                                    cmd3.CommandText = "PRAGMA index_info('" + index.Key + "');";

                                    using (DbDataReader indexInfoReader = cmd3.ExecuteReader())
                                    {
                                        while (indexInfoReader.Read())
                                        {
                                            if (!primaryKeyColumns.Contains(indexInfoReader.GetValue(2).ToString()))
                                            {
                                                presentIndexes.Add([
                                                    (index.Value == "1") ? "0" : "1",
                                                    index.Key,
                                                    (Convert.ToInt32(indexInfoReader.GetValue(0)) + 1).ToString(),
                                                    indexInfoReader.GetValue(2).ToString(),
                                                    string.Empty
                                                ]);
                                            }
                                        }
                                    }
                                }
                            }
                        }

                        // sqlite is really weird with its uniques and their behavior so have to do this madness
                        if (presentIndexes.Count > 0)
                        {
                            using (DbCommand cmd4 = conn.CreateCommand())
                            {
                                cmd4.CommandTimeout = 0;
                                cmd4.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND tbl_name = '" + table + "';";

                                using (DbDataReader sqlReader = cmd4.ExecuteReader())
                                {
                                    while (sqlReader.Read())
                                    {
                                        if (!sqlReader.IsDBNull(0))
                                        {
                                            string createSql = sqlReader.GetString(0);
                                            List<string> tokens = Tokenize(createSql);

                                            for (int i = 0; i < tokens.Count; i++)
                                            {
                                                if (!tokens[i].Equals("UNIQUE", StringComparison.OrdinalIgnoreCase))
                                                    continue;

                                                List<string> columns = [];
                                                string conflict = string.Empty;

                                                int j = i + 1;

                                                if (j < tokens.Count && tokens[j] == "(")
                                                {
                                                    j++;
                                                    while (j < tokens.Count && tokens[j] != ")")
                                                    {
                                                        if (tokens[j] != ",")
                                                            columns.Add(tokens[j]);
                                                        j++;
                                                    }
                                                    j++;
                                                }

                                                for (; j < tokens.Count; j++)
                                                {
                                                    if (tokens[j] == "," || ConstraintStarters.Contains(tokens[j]))
                                                        break;

                                                    if (tokens[j].Equals("ON", StringComparison.OrdinalIgnoreCase)
                                                        && j + 2 < tokens.Count
                                                        && tokens[j + 1].Equals("CONFLICT", StringComparison.OrdinalIgnoreCase))
                                                    {
                                                        conflict = tokens[j + 2].ToUpperInvariant();
                                                        break;
                                                    }
                                                }

                                                if (columns.Count == 0)
                                                    continue;

                                                for (int p = 0; p < presentIndexes.Count; p++)
                                                {
                                                    foreach (string column in columns)
                                                    {
                                                        if (!presentIndexes[p][3].Equals(column, StringComparison.OrdinalIgnoreCase))
                                                            continue;

                                                        presentIndexes[p][4] = conflict;
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table index information from database for {0} {1}", table, ex.Message);
                    return false;
                }

                if (!presentIndexes.Count.Equals(indexes.Count))
                {
                    if (logOut)
                        m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} index count does not match got {1}, expecting {2}",
                                                   table, presentIndexes.Count.ToString(), indexes.Count.ToString());
                    return false;
                }

                foreach (string[] index in indexes)
                {
                    string[] found = null;
                    foreach (string[] presentIndex in presentIndexes)
                    {
                        if (StructuralComparisons.StructuralEqualityComparer.Equals(index, presentIndex))
                        {
                            found = presentIndex;
                            break;
                        }
                    }
                    if (found is null)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, index not found \nShould have:\n{1}",
                                table, string.Join(' ', index));
                        return false;
                    }
                }
                return true;

                // SQLite does not have charset or collation specifics, all assumed UTF-8
            }
            return false;
        }

        /// <summary>
        /// Perform a single table check against a given schema file, option log output
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="table"></param>
        /// <param name="filePath"></param>
        /// <param name="logOut"></param>
        /// <returns></returns>
        public static bool MySQL_PerformTableCheck(DbConnection conn, string table, string filePath, bool logOut = false)
        {
            List<Dictionary<string, string>> csvData = [];
            List<string[]> indexes = [];
            string[] extra = [];
            string charset = "";

            if (logOut)
                m_log.DebugFormat("[MIGRATIONS CHECK]: {0} ", filePath);

            if (MySQL_ParseSchemaFile(table, filePath, ref csvData, ref indexes, ref charset, ref extra))
            {
                // Check table structure
                using (DbCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "SELECT COLUMN_NAME, DATA_TYPE, CHARACTER_MAXIMUM_LENGTH, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT, COLUMN_KEY, CHARACTER_SET_NAME, COLLATION_NAME " +
                                        " FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME=\""
                                        + table + "\" AND TABLE_SCHEMA=\"" + conn.Database + "\"";

                    List<Dictionary<string, string>> csvRow = [];

                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            csvRow.Add(
                            new Dictionary<string, string>
                            {
                                 { "column_name", reader.GetValue(0).ToString() },
                                 { "data_type", reader.GetValue(1).ToString() },
                                 { "character_maximum_length", reader.GetValue(2).ToString() },
                                 { "column_type", reader.GetValue(3).ToString() },
                                 { "is_nullable", reader.GetValue(4).ToString() },
                                 { "column_default", reader.GetValue(5).ToString() },
                                 { "column_key", reader.GetValue(6).ToString() },
                                 { "character_set_name", reader.GetValue(7).ToString() },
                                 { "collation_name", reader.GetValue(8).ToString() }
                            });
                        }
                        reader.Close();
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table schema from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    if (csvRow.Count < 1)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not contain any rows, expected {1}",
                                            table, csvData.Count.ToString());
                        return false;
                    }
                    
                    if (!csvData.Count.Equals(csvRow.Count))
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} row count does not match, expected {1} got {2}",
                                            table, csvData.Count.ToString(), csvRow.Count.ToString());

                        return false;
                    }

                    int ordinal = 0;
                    bool isEqual = true;
                    for (; ordinal < csvData.Count; ordinal++)
                    {
                        Dictionary<string, string> entry = csvData[ordinal];

                        foreach (KeyValuePair<string, string> row in entry)
                        {
                            if (csvRow[ordinal].TryGetValue(row.Key, out string value))
                            {
                                if (!entry[row.Key].Equals(value))
                                {
                                    isEqual = false;
                                    break;
                                }
                            }
                        }
                        if (!isEqual)
                            break;
                    }

                    if (!isEqual)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema at position {1} should be:\n{2}\nGot:\n{3}",
                                            table, ordinal.ToString(), string.Join(" ", new List<string>(csvData[ordinal].Values)), string.Join(" ", new List<string>(csvRow[ordinal].Values)));
                        return false;
                    }

                }

                List<string[]> presentIndexes = [];

                // Check table indexes
                using (DbCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "SHOW INDEXES FROM " + table + ";";
                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            presentIndexes.Add([
                            reader.GetValue(1).ToString(),
                            reader.GetValue(2).ToString(),
                            reader.GetValue(3).ToString(),
                            reader.GetValue(4).ToString(),
                            string.Empty]);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table index information from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    if (!presentIndexes.Count.Equals(indexes.Count))
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} index count does not match, expecting {1}",
                                                       table, indexes.Count.ToString());
                        return false;
                    }

                    int indexordinal = 0;
                    foreach (string[] index in indexes)
                    {
                        if (!StructuralComparisons.StructuralEqualityComparer.Equals(index, presentIndexes[indexordinal]))
                        {
                            if (logOut)
                                m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, index mismatch at {1}\nShould be:\n{2}\nGot:\n{3}",
                                    table, indexordinal.ToString(), string.Join(' ', presentIndexes[indexordinal]), string.Join(' ', index));
                            return false;
                        }
                        indexordinal++;
                    }
                }

                // Check charset
                using (DbCommand cmd = conn.CreateCommand())
                {
                    string tablecharset = "";
                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "SELECT CCSA.character_set_name FROM information_schema.`TABLES` T," +
                        " information_schema.`COLLATION_CHARACTER_SET_APPLICABILITY` CCSA" +
                        " WHERE CCSA.collation_name = T.table_collation" +
                        " AND T.table_schema = '" + conn.Database + "' AND T.table_name = \"" + table + "\";";
                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            tablecharset = reader.GetValue(0).ToString();
                        }
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table charset information from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    if (!charset.Equals(tablecharset) && !string.IsNullOrEmpty(charset))
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, charset is {1}, should be {2} ",
                            table, tablecharset, charset);
                        return false;
                    }
                }

                // Check extras, mainly auto_increment
                if (extra.Length > 0)
                {
                    using (DbCommand cmd = conn.CreateCommand())
                    {
                        int auto_increment = 0;
                        string ivalue = "0";
                        cmd.CommandTimeout = 0;

                        cmd.CommandText = "SELECT `AUTO_INCREMENT` FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = '" + conn.Database + "'" +
                            "AND TABLE_NAME = '" + table + "';";
                        try
                        {
                            using DbDataReader reader = cmd.ExecuteReader();
                            while (reader.Read())
                            {
                                ivalue = reader.GetValue(0).ToString();
                            }
                        }
                        catch (Exception ex)
                        {
                            if (logOut)
                                m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table extra information from database for {0} {1}", table, ex.Message);
                            return false;
                        }

                        if (!int.TryParse(ivalue, out auto_increment))
                        {
                            if (logOut)
                                m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not parse table auto_increment information from database for {0} got: {1}", table, ivalue);
                            return false;
                        }

                        if (extra.Length.Equals(7))
                        {
                            if (!string.IsNullOrEmpty(extra[6]))
                            {
                                if (auto_increment < int.Parse(extra[6]))
                                {
                                    if (logOut)
                                        m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, auto_increment is {1}, should be {2} or greater ",
                                            table, auto_increment.ToString(), extra[6]);
                                    return false;
                                }
                            }
                        }

                        if (extra.Length.Equals(6))
                        {
                            if (auto_increment.Equals(0))
                            {
                                if (logOut)
                                    m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, auto_increment is {1}, should be {2} ",
                                        table, auto_increment.ToString(), "greater 0");
                                return false;
                            }
                        }
                    }

                    using (DbCommand cmd = conn.CreateCommand())
                    {
                        string extra_column = string.Empty;
                        cmd.CommandTimeout = 0;
                        cmd.CommandText = "SELECT COLUMN_NAME, EXTRA " +
                                            " FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME=\""
                                            + table + "\" AND TABLE_SCHEMA=\"" + conn.Database + "\" AND EXTRA = \"AUTO_INCREMENT\"";
                        try
                        {
                            using DbDataReader reader = cmd.ExecuteReader();
                            while (reader.Read())
                            {
                                extra_column = reader.GetValue(0).ToString();
                            }
                        }
                        catch (Exception ex)
                        {
                            if (logOut)
                                m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table extra information from database for {0} {1}", table, ex.Message);
                            return false;
                        }

                        if (string.IsNullOrEmpty(extra_column))
                        {
                            if (logOut)
                                m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, auto_increment should be field {2}",
                                    table, extra[2]);
                            return false;
                        }
                    }
                }

                return true;
            }
            m_log.ErrorFormat("[MIGRATIONS CHECK]: Unable to read table schema file for {0} : {1}", table, filePath);
            return false;
        }

        /// <summary>
        /// Perform a single table check against a given schema file, option log output
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="table"></param>
        /// <param name="filePath"></param>
        /// <param name="logOut"></param>
        /// <returns></returns>
        public static bool PGSQL_PerformTableCheck(DbConnection conn, string table, string filePath, bool logOut = true)
        {
            List<Dictionary<string, string>> csvData = [];
            List<string[]> indexes = [];
            List<string[]> sequences = [];
            string charset = "";

            m_log.DebugFormat("[MIGRATIONS CHECK]: {0} ", filePath);
            if (PGSQL_ParseSchemaFile(table, filePath, ref csvData, ref indexes, ref charset, ref sequences))
            {
                // Check table structure
                using (DbCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "SELECT " +
                        "cols.column_name, " +
                        "cols.data_type, " +
                        "cols.character_maximum_length, " +
                        "cols.numeric_precision, " +
                        "cols.numeric_scale, " +
                        "cols.is_nullable, " +
                        "cols.column_default, " +
                        "CASE " +
                        "    WHEN tc.constraint_type IS NOT NULL THEN tc.constraint_type " +
                        "    ELSE 'NONE' " +
                        "END AS column_key, " +
                        "cols.character_set_name, " +
                        "cols.collation_name " +
                        "    FROM " +
                        "    information_schema.columns AS cols" +
                        "LEFT JOIN " +
                        "    information_schema.key_column_usage AS kcu " +
                        "    ON cols.table_name = kcu.table_name " +
                        "    AND cols.column_name = kcu.column_name" +
                        "LEFT JOIN " +
                        "    information_schema.table_constraints AS tc " +
                        "    ON kcu.constraint_name = tc.constraint_name" +
                        "    AND tc.table_name = '" + table + "'" +
                        "WHERE " +
                        "    cols.table_name = '" + table + "';";

                    List<Dictionary<string, string>> csvRow = [];

                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            csvRow.Add(
                            new Dictionary<string, string>
                            {
                                 { "column_name", reader.GetValue(0).ToString() },
                                 { "data_type", reader.GetValue(1).ToString() },
                                 { "character_maximum_length", reader.GetValue(2).ToString() },
                                 { "numeric_precision", reader.GetValue(3).ToString() },
                                 { "numeric_scale", reader.GetValue(4).ToString() },
                                 { "is_nullable", reader.GetValue(5).ToString() },
                                 { "column_default", reader.GetValue(6).ToString() },
                                 { "column_key", reader.GetValue(7).ToString() },
                                 { "character_set_name", reader.GetValue(8).ToString() },
                                 { "collation_name", reader.GetValue(9).ToString() }
                            });
                        }
                        reader.Close();
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table schema from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    if (csvRow.Count < 1)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not contain any rows, expected {1}",
                                            table, csvData.Count.ToString());
                        return false;
                    }

                    if (!csvData.Count.Equals(csvRow.Count))
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} row count does not match {1}",
                                            table, csvData.Count.ToString());
                        return false;
                    }

                    int ordinal = 0;
                    bool isEqual = true;
                    for (; ordinal < csvData.Count; ordinal++)
                    {
                        Dictionary<string, string> entry = csvData[ordinal];

                        foreach (KeyValuePair<string, string> row in entry)
                        {
                            if (csvRow[ordinal].TryGetValue(row.Key, out string value))
                            {
                                if (!entry[row.Key].Equals(value))
                                {
                                    isEqual = false;
                                    break;
                                }
                            }
                        }
                        if (!isEqual)
                            break;
                    }

                    if (!isEqual)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema at position {1} should be:\n{2}\nGot:\n{3}",
                                            table, ordinal.ToString(), string.Join(" ", new List<string>(csvData[ordinal].Values)), string.Join(" ", new List<string>(csvRow[ordinal].Values)));
                        return false;
                    }
                }

                List<string[]> presentIndexes = [];

                // Check table indexes
                using (DbCommand cmd = conn.CreateCommand())
                {
                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "SELECT" +
                        "    c.relname AS table_name," +
                        "    CASE" +
                        "        WHEN i.indisunique THEN 0" +
                        "        ELSE 1" +
                        "    END AS non_unique," +
                        "    c2.relname AS key_name," +
                        "		    CASE" +
                        "        WHEN ct.contype = 'p' THEN 'PRIMARY'" +
                        "        ELSE 'other'" +
                        "    END AS key_type," +
                        "    (array_position(i.indkey, a.attnum)) AS seq_in_index," +
                        "    a.attname AS column_name" +
                        "FROM" +
                        "    pg_class c" +
                        "JOIN" +
                        "    pg_index i ON c.oid = i.indrelid" +
                        "JOIN" +
                        "    pg_class c2 ON i.indexrelid = c2.oid" +
                        "JOIN" +
                        "    pg_attribute a ON a.attrelid = c.oid" +
                        "    AND a.attnum = ANY(i.indkey)" +
                        "LEFT JOIN" +
                        "    pg_constraint ct ON ct.conindid = i.indexrelid" +
                        "WHERE" +
                        "    c.relname = '" + table + "'" +
                        "ORDER BY" +
                        "    key_name," +
                        "    seq_in_index;";

                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            presentIndexes.Add([
                            reader.GetValue(1).ToString(),
                            reader.GetValue(2).ToString(),
                            reader.GetValue(3).ToString(),
                            reader.GetValue(4).ToString(),
                            reader.GetValue(5).ToString()]);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table index information from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    if (!presentIndexes.Count.Equals(indexes.Count))
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} index count does not match, expecting {1}",
                                                       table, indexes.Count.ToString());
                        return false;
                    }

                    int indexordinal = 0;
                    foreach (string[] index in indexes)
                    {
                        if (!StructuralComparisons.StructuralEqualityComparer.Equals(index, presentIndexes[indexordinal]))
                        {
                            if (logOut)
                                m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, index mismatch at {1}\nShould be:\n{2}\nGot:\n{3}",
                                    table, indexordinal.ToString(), string.Join(' ', presentIndexes[indexordinal]), string.Join(' ', index));
                            return false;
                        }
                        indexordinal++;
                    }
                }

                // Check charset. Postgresql only does this for the whole db, not per table, but check anyways
                using (DbCommand cmd = conn.CreateCommand())
                {
                    string tablecharset = "";
                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "SELECT character_set_name FROM information_schema.character_sets;";

                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            tablecharset = reader.GetValue(0).ToString();
                        }
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read table charset information from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    if (!charset.Equals(tablecharset) && !string.IsNullOrEmpty(charset))
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Table {0} does not match schema, charset is {1}, should be {2} ",
                            table, tablecharset, charset);
                        return false;
                    }
                }

                // Need to check sequences for postgres cause it doesn't auto increment
                using (DbCommand cmd = conn.CreateCommand())
                {
                    List<string[]> presentSequences = [];

                    cmd.CommandTimeout = 0;

                    cmd.CommandText = "SELECT sequence_name, start_value, minimum_value, maximum_value, increment FROM information_schema.sequences;";

                    try
                    {
                        using DbDataReader reader = cmd.ExecuteReader();
                        while (reader.Read())
                        {
                            presentSequences.Add([
                            reader.GetValue(0).ToString(),
                            reader.GetValue(1).ToString(),
                            reader.GetValue(2).ToString(),
                            reader.GetValue(3).ToString(),
                            reader.GetValue(4).ToString()]);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (logOut)
                            m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not read sequence information from database for {0} {1}", table, ex.Message);
                        return false;
                    }

                    foreach (string[] sequence in sequences)
                    {
                        if (!presentSequences.Contains(sequence))
                        {
                            if (logOut)
                                m_log.ErrorFormat("[MIGRATIONS CHECK]: Could not find sequence required for table {0} does not match schema, require {2} ",
                                table, string.Join(",", sequence));
                            return false;
                        }
                    }
                }

                return true;
            }
            m_log.ErrorFormat("[MIGRATIONS CHECK]: Unable to read table schema file for {0} : {1}", table, filePath);
            return false;
        }
    }
}
