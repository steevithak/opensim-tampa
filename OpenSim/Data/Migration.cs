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

using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;
using log4net;

namespace OpenSim.Data
{
    public class Migration
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected string _type;
        protected DbConnection _conn;
        protected Assembly _assem;
        protected static bool _debug;

        // For converting Migrations to actual tables
        private static Dictionary<string, List<string>> SQLite_typeToTablesMap = new()
        {
            { "AgentPrefs", new List<string> { "AgentPrefs" } },
            { "AssetStore", new List<string> { "assets" } },
            { "AuthStore", new List<string> { "auth", "tokens" } },
            { "Avatar", new List<string> { "Avatars" } },
            { "EstateStore", new List<string> { "estate_groups", "estate_settings", "estate_managers", "estate_map", "estate_users", "estateban" } },
            { "FriendsStore", new List<string> { "Friends" } },
            { "FSAssetStore", new List<string> { "fsassets" } },
            { "GridUserStore", new List<string> { "GridUser" } },
            { "HGTravelStore", new List<string> { "hg_traveling_data" } },
            { "IM_Store", new List<string> { "im_offline" } },
            { "InventoryStore", new List<string> { "inventoryitems", "inventoryfolders" } },
            { "MuteListStore", new List<string> { "MuteList" } },
            { "os_groups_Store", new List<string> { "os_groups_groups", "os_groups_membership", "os_groups_roles", "os_groups_rolemembership", "os_groups_invites", "os_groups_notices", "os_groups_principals" } },
            { "RegionStore", new List<string> { "prims", "primshapes", "primitems", "terrain", "land", "landaccesslist", "regionban", "regionsettings", "regionwindlight", "spawn_points", "regionenvironment", "bakedterrain" } },
            { "UserAccount", new List<string> { "UserAccounts" } },
            { "UserProfiles", new List<string> { "classifieds", "usernotes", "userpicks", "userprofile", "userdata", "usersettings" } },
        };

        private static Dictionary<string, List<string>> MySQL_typeToTablesMap = new()
        {
            { "AgentPrefs", new List<string> { "AgentPrefs" } },
            { "AssetStore", new List<string> { "assets" } },
            { "AuthStore", new List<string> { "auth", "tokens" } },
            { "Avatar", new List<string> { "Avatars" } },
            { "EstateStore", new List<string> { "estate_groups", "estate_settings", "estate_managers", "estate_map", "estate_users", "estateban" } },
            { "FriendsStore", new List<string> { "Friends" } },
            { "FSAssetStore", new List<string> { "fsassets" } },
            { "GridStore", new List<string> { "regions" } },
            { "GridUserStore", new List<string> { "GridUser" } },
            { "HGTravelStore", new List<string> { "hg_traveling_data" } },
            { "IM_Store", new List<string> { "im_offline" } },
            { "InventoryStore", new List<string> { "inventoryitems", "inventoryfolders" } },
            { "MuteListStore", new List<string> { "MuteList" } },
            { "os_groups_Store", new List<string> { "os_groups_groups", "os_groups_membership", "os_groups_roles", "os_groups_rolemembership", "os_groups_invites", "os_groups_notices", "os_groups_principals" } },
            { "Presence", new List<string> { "Presence" } },
            { "RegionStore", new List<string> { "prims", "primshapes", "primitems", "terrain", "land", "landaccesslist", "regionban", "regionsettings", "regionwindlight", "spawn_points", "regionenvironment", "regionextra", "bakedterrain" } },
            { "UserAccount", new List<string> { "UserAccounts" } },
            { "UserProfiles", new List<string> { "classifieds", "usernotes", "userpicks", "userprofile", "userdata", "usersettings" } },
        };

        private static Dictionary<string, List<string>> PGSQL_typeToTablesMap = new()
        {
            { "AgentPrefs", new List<string> { "AgentPrefs" } },
            { "AssetStore", new List<string> { "assets" } },
            { "AuthStore", new List<string> { "auth", "tokens" } },
            { "Avatar", new List<string> { "Avatars" } },
            { "EstateStore", new List<string> { "estate_groups", "estate_settings", "estate_managers", "estate_map", "estate_users", "estateban" } },
            { "FriendsStore", new List<string> { "Friends" } },
            { "FSAssetStore", new List<string> { "fsassets" } },
            { "GridStore", new List<string> { "regions" } },
            { "GridUserStore", new List<string> { "GridUser" } },
            { "HGTravelStore", new List<string> { "hg_traveling_data" } },
            { "IM_Store", new List<string> { "im_offline" } },
            { "InventoryStore", new List<string> { "inventoryitems", "inventoryfolders" } },
            { "MuteListStore", new List<string> { "MuteList" } },
            { "os_groups_Store", new List<string> { "os_groups_groups", "os_groups_membership", "os_groups_roles", "os_groups_rolemembership", "os_groups_invites", "os_groups_notices", "os_groups_principals" } },
            { "Presence", new List<string> { "Presence" } },
            { "RegionStore", new List<string> { "prims", "primshapes", "primitems", "terrain", "land", "landaccesslist", "regionban", "regionsettings", "regionwindlight", "spawn_points", "regionenvironment", "regionextra", "bakedterrain" } },
            { "UserAccount", new List<string> { "UserAccounts" } },
            { "UserProfiles", new List<string> { "classifieds", "usernotes", "userpicks", "userprofile", "userdata", "usersettings" } },
        };

        public static Dictionary<string, List<string>> typeToTablesMap = [];

        /// <summary>Have the parameterless constructor just so we can specify it as a generic parameter with the new() constraint.
        /// Currently this is only used in the tests. A Migration instance created this way must be then
        /// initialized with Initialize(). Regular creation should be through the parameterized constructors.
        /// </summary>
        public Migration()
        {
        }

        public Migration(DbConnection conn, Assembly assem, string subtype, string type)
        {
            Initialize(conn, assem, type, subtype);
        }

        public Migration(DbConnection conn, Assembly assem, string type)
        {
            Initialize(conn, assem, type, "");
        }

        /// <summary>Must be called after creating with the parameterless constructor.
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="assem"></param>
        /// <param name="subtype"></param>
        /// <param name="type"></param>
        public void Initialize(DbConnection conn, Assembly assem, string type, string subtype)
        {
            _type = type;
            _conn = conn;
            _assem = assem;
            _debug = false;
        }

        /// <summary>
        /// Gets the filenames of all schema files
        /// </summary>
        /// <param name="dbType"></param>
        /// <param name="table"></param>
        /// <returns></returns>
        public static List<string> GetSchemaFiles(string basePath, string dbType, string table)
        {
            string searchPattern = dbType + "_" + table.ToLower() + "_*.schema";
            //List<string> schemas = Directory.EnumerateFiles(Path.Combine(basePath, dbType, "Migrations"), searchPattern)
            //    .Select(Path.GetFileName).OrderBy(filename => filename, new NaturalComparer()).ToList();
            List<string> schemas = [];
            IEnumerable<string> files = Directory.EnumerateFiles(Path.Combine(basePath, "Migrations", dbType), searchPattern);
            if (files.Any())
            {
                foreach (string filePath in files)
                {
                    schemas.Add(Path.GetFileName(filePath));
                }
                schemas.Sort(new NaturalComparer());

                return schemas;
            }
            else
                throw new Exception("Could not find any schema files matching " + dbType + "_" + table + " in " + basePath + "/Migrations/" + dbType);
        }

        /// <summary>
        /// Creating tables for a given migration directly from schema files
        /// </summary>
        /// <param name="type"></param>
        private void CreateTables(DbConnection connection, string dbType, string type)
        {
            List<string> tables = TypeToTables(dbType, type);

            if (tables.Count > 0)
            {
                foreach (string table in tables)
                {
                    CreateTable(connection, table);
                }
            }
        }

        private void CreateTable(DbConnection connection, string table)
        {
            Regex versionRegex = new(@"_(\d+)\.schema$");

            string dbType = GetDBType(connection);
            string basePath = Path.GetDirectoryName(Assembly.GetEntryAssembly().Location);
            List<string> schemas = GetSchemaFiles(basePath, dbType, table);
            string tableVersion = GetVersionNumber(schemas[^1]);

            // Sort them by version number
            schemas = [.. schemas.OrderBy(x => int.Parse(versionRegex.Match(x).Groups[1].Value))];

            string filePath = Path.Combine(basePath, "Migrations", dbType, schemas.Last().ToString());

            if (filePath.Contains(dbType) && filePath.Contains(table, StringComparison.CurrentCultureIgnoreCase))
            {
                if (TableExist(connection, table))
                {
                    // If it does, is it proper?
                    if (CheckTableSchema.PerformTableCheck(connection, table, filePath, _debug))
                        m_log.DebugFormat("[MIGRATIONS]: Table {0} already exists and is up to date version {1}!", table, tableVersion);
                    else
                        m_log.ErrorFormat("[MIGRATIONS]: Table {0} already exists, but failed schema check!", table);
                }
                else
                {
                    m_log.DebugFormat("[MIGRATIONS]: Create table {0} ", table);
                    switch (dbType)
                    {
                        case "MySQL":
                            MySQL_CreateTable(table, filePath, tableVersion);
                            break;
                        case "SQLite":
                            SQLite_CreateTable(table, filePath, tableVersion);
                            break;
                        case "PGSQL":
                            PGSQL_CreateTable(table, filePath, tableVersion);
                            break;
                    }
                }
            }
            else
                m_log.ErrorFormat("[MIGRATIONS]: Unable to determine schema file ", filePath);
        }

        /// <summary>
        /// Create a table from file
        /// </summary>
        /// <param name="table"></param>
        /// <param name="filePath"></param>
        private void MySQL_CreateTable(string table, string filePath, string tableVersion)
        {
            m_log.InfoFormat("[MIGRATIONS]: Creating MySQL table {0}", table);
            List<string> indexes = [];
            List<string> extras = [];
            string charset = "";
            //Regex CSVParser = new Regex(",(?=(?:[^\']*\'[^\']*\')*(?![^\']*\'))");
            Regex CSVParser = new Regex(",(?:(?<=\\))|(?<![)'\\w\\s]))\\s*\\s*(?![^']*'[^']*$|[^()]*\\))");

            if (File.Exists(filePath))
            {
                string[] lines = File.ReadAllLines(filePath);
                StringBuilder commandBuilder = new();
                commandBuilder.AppendLine("CREATE TABLE IF NOT EXISTS " + table + " (");

                // Go through schema file and build sql command for create table
                for (int i = 1; i < lines.Length; i++)
                {
                    // # are comments and ignored completely
                    if (!lines[i].StartsWith("EXTRA") && !lines[i].StartsWith("INDEX") && !lines[i].StartsWith("CHARSET") && !lines[i].StartsWith("#"))
                    {
                        string[] columns = CSVParser.Split(lines[i]);

                        string columnName = columns[0];
                        string dataType = columns[1];
                        string dataSize = columns[2]; // Unused
                        string column_type = columns[3];
                        string isNullable = columns[4];
                        string columnDefault = columns[5];
                        string columnKey = columns[6]; // Unused
                        string characterSetName = columns[7];
                        string collationName = columns[8];

                        commandBuilder.AppendLine();

                        // Parse parts to string builder
                        commandBuilder.Append($"{columnName} {column_type}");

                        if (!string.IsNullOrEmpty(characterSetName) && !string.IsNullOrEmpty(collationName))
                            commandBuilder.Append($" CHARACTER SET {characterSetName} COLLATE {collationName}");

                        if (isNullable == "YES")
                            commandBuilder.Append(" NULL");
                        else
                            commandBuilder.Append(" NOT NULL");

                        if (!string.IsNullOrEmpty(columnDefault))
                        {
                            if (!dataType.Equals("float") && !dataType.Equals("int") && !dataType.Equals("decimal") && !dataType.Equals("double"))
                                commandBuilder.Append($" DEFAULT {columnDefault}");
                            else
                                commandBuilder.Append($" DEFAULT {columnDefault}");
                        }

                        //if (!string.IsNullOrEmpty(columnKey))
                        //    commandBuilder.Append($" {columnKey}");

                        commandBuilder.Append(',');
                    }
                    else if (lines[i].StartsWith("INDEX"))
                        indexes.Add(MySQL_ParseIndex(lines[i]));
                    else if (lines[i].StartsWith("CHARSET"))
                    {
                        charset = lines[i].Split(',')[1];
                    }
                    else if (lines[i].StartsWith("EXTRA"))
                        extras.Add(MySQL_ParseExtra(lines[i], table)); 
                }

                // Add each index as new line after the columns are done
                if (indexes.Count > 0)
                {
                    foreach (string index in indexes)
                    {
                        commandBuilder.AppendLine(index);
                        if (!index.Equals(indexes[^1]))
                            commandBuilder.Append(',');
                    }
                }

                // Prevent erroneous comma
                if (commandBuilder.Length > 0 && commandBuilder[commandBuilder.Length - 1] == ',')
                {
                    commandBuilder.Remove(commandBuilder.Length - 1, 1);
                }

                // Make sure we have a sane charset
                charset = (charset.Equals("utf8mb4") || charset.Equals("utf8mb3") || charset.Equals("latin1")) ? charset : "utf8mb4";
                commandBuilder.AppendLine(") ENGINE=InnoDB DEFAULT CHARSET = " + charset + " COLLATE = " + charset + "_general_ci");

                // Finally add the version to it
                commandBuilder.AppendLine(" COMMENT = 'VERSION:" + tableVersion + "';");

                if (extras.Count > 0)
                {
                    foreach (string extra in extras)
                    {
                        commandBuilder.AppendLine(extra);
                    }
                }

                // Create the table 
                string createTableCommand = commandBuilder.ToString();

                m_log.DebugFormat("[MIGRATIONS]: Create table with sql command: \n {0}", createTableCommand);
                if (RunDbCommand(createTableCommand, out int ReturnValue))
                    m_log.DebugFormat("[MIGRATIONS]: Create table with sql command: \n {0}", createTableCommand);
                else
                    m_log.DebugFormat("[MIGRATIONS]: Failed to create table {0}: {1}", table, ReturnValue.ToString());
            }
            else
            {
                throw new Exception("Could not find schema file for " + table);
            }
        }

        /// <summary>
        /// Create a table from file
        /// </summary>
        /// <param name="table"></param>
        /// <param name="filePath"></param>
        private void PGSQL_CreateTable(string table, string filePath, string tableVersion)
        {
            m_log.InfoFormat("[MIGRATIONS]: Creating PGSQL table {0}", table);
            List<string> indexes = [];
            string charset = "";
            //Regex CSVParser = new Regex(",(?=(?:[^\']*\'[^\']*\')*(?![^\']*\'))");
            Regex CSVParser = new Regex(",(?:(?<=\\))|(?<![)'\\w\\s]))\\s*\\s*(?![^']*'[^']*$|[^()]*\\))");

            if (File.Exists(filePath))
            {
                string[] lines = File.ReadAllLines(filePath);
                StringBuilder commandBuilder = new();

                // Check for sequences to create first
                for (int i = 1; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("SEQUENCE"))
                    {
                        string[] sequenceParts = lines[i].Split([',']);
                        string sequenceName = sequenceParts[1];
                        string sequenceStart = sequenceParts[2];
                        string sequenceMin = sequenceParts[3];
                        string sequenceMax = sequenceParts[4];
                        string sequenceInc = sequenceParts[5];

                        commandBuilder.AppendLine("CREATE SEQUENCE IF NOT EXISTS \"" +  sequenceName + "\" " +
                        " START " + sequenceStart +
                        " MINVALUE " + sequenceMin +
                        " MAXVALUE " + sequenceMax +
                        " INCREMENT " + sequenceInc + ";");
                    }
                }

                commandBuilder.AppendLine("CREATE TABLE IF NOT EXISTS " + table + " (");

                // Go through schema file and build sql command for create table
                for (int i = 1; i < lines.Length; i++)
                {
                    // # are comments and ignored completely
                    if (!lines[i].StartsWith("INDEX") && !lines[i].StartsWith("CHARSET") && !lines[i].StartsWith("#"))
                    {
                        string[] columns = CSVParser.Split(lines[i]);

                        string columnName = columns[0];
                        string dataType = columns[1];
                        string dataSize = columns[2];
                        string numericPrecision = columns[3];
                        string numericScale = columns[4];
                        string isNullable = columns[5];
                        string columnDefault = columns[6];
                        string columnKey = columns[7]; // Unused
                        string characterSetName = columns[8];
                        string collationName = columns[9];

                        commandBuilder.AppendLine();

                        // Parse parts to string builder
                        if (!string.IsNullOrEmpty(dataSize))
                        {
                            if (long.TryParse(dataSize, out long length))
                            {
                                if (length < 65535)
                                {
                                    if (dataType.Equals("enum"))
                                        commandBuilder.Append($"{columnName} {dataType}('true','false')");
                                    else
                                        commandBuilder.Append($"{columnName} {dataType}({length})");
                                }
                                else
                                    commandBuilder.Append($"{columnName} {dataType}");
                            }
                        }
                        else if (!string.IsNullOrEmpty(numericPrecision) && !string.IsNullOrEmpty(numericScale))
                        {
                            commandBuilder.Append($"{columnName} {dataType}({numericPrecision},{numericScale})");
                        }
                        else
                            commandBuilder.Append($"{columnName} {dataType}");


                        if (!string.IsNullOrEmpty(characterSetName) && !string.IsNullOrEmpty(collationName))
                            commandBuilder.Append($" CHARACTER SET {characterSetName} COLLATE {collationName}");

                        if (isNullable == "YES")
                            commandBuilder.Append(" NULL");
                        else
                            commandBuilder.Append(" NOT NULL");

                        if (!string.IsNullOrEmpty(columnDefault))
                        {
                            if (!dataType.Equals("float") && !dataType.Equals("int") && !dataType.Equals("decimal") && !dataType.Equals("double"))
                                commandBuilder.Append($" DEFAULT {columnDefault}");
                            else
                                commandBuilder.Append($" DEFAULT {columnDefault}");
                        }

                        //if (!string.IsNullOrEmpty(columnKey))
                        //    commandBuilder.Append($" {columnKey}");

                        commandBuilder.Append(',');
                    }
                    else if (lines[i].StartsWith("INDEX"))
                        indexes.Add(MySQL_ParseIndex(lines[i]));
                    else if (lines[i].StartsWith("CHARSET"))
                    {
                        charset = lines[i].Split(',')[1];
                    }
                }

                // Prevent erroneous comma
                if (commandBuilder.Length > 0 && commandBuilder[commandBuilder.Length - 1] == ',')
                {
                    commandBuilder.Remove(commandBuilder.Length - 1, 1);
                }

                commandBuilder.AppendLine(")");

                // Finally add the version to it
                commandBuilder.AppendLine(" COMMENT = 'VERSION:" + tableVersion + "';");

                // Append any indexes
                if (indexes.Count > 0)
                {
                    foreach (string index in indexes)
                    {
                        commandBuilder.AppendLine(index);
                        if (!index.Equals(indexes[^1]))
                            commandBuilder.Append(';');
                    }
                }

                // Create the table 
                string createTableCommand = commandBuilder.ToString();

                m_log.DebugFormat("[MIGRATIONS]: Create table with sql command: \n {0}", createTableCommand);
                if (RunDbCommand(createTableCommand, out int ReturnValue))
                    m_log.DebugFormat("[MIGRATIONS]: Create table with sql command: \n {0}", createTableCommand);
                else
                    m_log.DebugFormat("[MIGRATIONS]: Failed to create table {0}: {1}", table, ReturnValue.ToString());
            }
            else
            {
                throw new Exception("Could not find schema file for " + table);
            }
        }

        private void SQLite_CreateTable(string table, string filePath, string tableVersion)
        {
            m_log.InfoFormat("[MIGRATIONS]: Creating SQLite table {0}", table);
            List<string> indexes = [];
            //Regex CSVParser = new Regex(",(?=(?:[^\']*\'[^\']*\')*(?![^\']*\'))");
            Regex CSVParser = new Regex(",(?:(?<=\\))|(?<![)'\\w\\s]))\\s*\\s*(?![^']*'[^']*$|[^()]*\\))");

            if (File.Exists(filePath))
            {
                string[] lines = File.ReadAllLines(filePath);
                StringBuilder commandBuilder = new();
                commandBuilder.AppendLine("CREATE TABLE IF NOT EXISTS " + table + " (");

                // Go through schema file and build sql command for create table
                for (int i = 1; i < lines.Length; i++)
                {
                    // # are comments and ignored completely
                    if (!lines[i].StartsWith("EXTRA") && !lines[i].StartsWith("INDEX") && !lines[i].StartsWith("CHARSET") && !lines[i].StartsWith("#"))
                    {
                        string[] columns = CSVParser.Split(lines[i]);

                        string columnName = columns[0];
                        string dataType = columns[1];
                        string dataSize = columns[2];
                        string isNullable = columns[3];
                        string columnDefault = columns[4];
                        string columnKey = columns[5];

                        commandBuilder.AppendLine();

                        // Parse parts to string builder
                        if (!string.IsNullOrEmpty(dataSize))
                        {
                            if (long.TryParse(dataSize, out long length))
                            {
                                if (length < 65535)
                                {
                                    commandBuilder.Append($"{columnName} {dataType}({length})");
                                }
                                else
                                    commandBuilder.Append($"{columnName} {dataType}");
                            }
                        }
                        else
                            commandBuilder.Append($"{columnName} {dataType}");

                        if (string.IsNullOrEmpty(columnKey))
                        {
                            if (isNullable == "YES")
                                commandBuilder.Append(" NULL");
                            else
                                commandBuilder.Append(" NOT NULL");
                        }

                        if (!string.IsNullOrEmpty(columnDefault))
                        {
                            if (!dataType.Equals("float") && !dataType.Equals("int") && !dataType.Equals("decimal") && !dataType.Equals("double"))
                                commandBuilder.Append($" DEFAULT {columnDefault}");
                            else
                                commandBuilder.Append($" DEFAULT {columnDefault}");
                        }

                        commandBuilder.Append(',');
                    }
                    else if (lines[i].StartsWith("INDEX"))
                        indexes.Add(SQLite_ParseIndex(table, lines[i]));
                }

                // Prevent erroneous comma
                if (commandBuilder.Length > 0 && commandBuilder[commandBuilder.Length - 1] == ',')
                {
                    commandBuilder.Remove(commandBuilder.Length - 1, 1);
                }

                commandBuilder.AppendLine();

                // Primary keys need to be added in create table
                if (indexes.Count > 0)
                {
                    commandBuilder.Append(',');
                    foreach (string index in indexes)
                    {
                        if (index.StartsWith("PRIMARY"))
                        {
                            commandBuilder.AppendLine();
                            commandBuilder.Append(index + ',');
                        }
                    }
                }

                // Prevent erroneous comma
                if (commandBuilder.Length > 0 && commandBuilder[commandBuilder.Length - 1] == ',')
                {
                    commandBuilder.Remove(commandBuilder.Length - 1, 1);
                }

                commandBuilder.AppendLine(");");

                // Other indexes can be created outside
                if (indexes.Count > 0)
                {
                    foreach (string index in indexes)
                    {
                        if (!index.StartsWith("PRIMARY"))
                        {
                            commandBuilder.AppendLine(index);
                        }
                    }
                }

                commandBuilder.AppendLine();

                // Create the table 
                string createTableCommand = commandBuilder.ToString();

                m_log.DebugFormat("[MIGRATIONS]: Create table with sql command: \n {0}", createTableCommand);
                if (RunDbCommand(createTableCommand, out int ReturnValue))
                    m_log.DebugFormat("[MIGRATIONS]: Create table with sql command: \n {0}", createTableCommand);
                else
                    m_log.DebugFormat("[MIGRATIONS]: Failed to create table {0}: {1}", table, ReturnValue.ToString());
            }
            else
            {
                throw new Exception("Could not find schema file for " + table);
            }
        }

        /// <summary>
        /// In new migration system each table has a comment with the version number the table should be at
        /// </summary>
        /// <param name="table"></param>
        /// <returns></returns>
        private int GetCurrentTableVersion(string table)
        {
            int version = -1;
            using (DbCommand cmd = _conn.CreateCommand())
            {
                try
                {
                    cmd.CommandText = "SELECT table_comment FROM information_schema.`TABLES` WHERE table_schema='" + _conn.Database + "' and table_name='" + table + "'";
                    using DbDataReader reader = cmd.ExecuteReader();
                    if (reader.Read())
                    {
                        string[] comment = reader["table_comment"].ToString().Split(':');
                        if (comment.Length == 2)
                        {
                            if (!string.IsNullOrEmpty(comment[1]))
                            {
                                if (int.TryParse(comment[1], out int result))
                                    version = result;
                            }
                        }
                    }
                    reader.Close();
                }
                catch (Exception e)
                {
                    m_log.ErrorFormat("[MIGRATIONS]: Could not retrieve table version of {0} \n {1}", table, e.Message);
                }
            }
            return version;
        }

        /// <summary>
        /// Schema files contain version information, grab it
        /// </summary>
        /// <param name="dbType"></param>
        /// <param name="table"></param>
        /// <returns></returns>
        private static int GetCurrentFileVersion(string dbType, string table)
        {
            Regex versionRegex = new(@"_(\d+)\.schema$");
            int version = 0;
            string basePath = Path.GetDirectoryName(Assembly.GetEntryAssembly().Location);
            List<string> schemas = GetSchemaFiles(basePath, dbType, table);

            if (schemas.Count > 0)
            {
                schemas = [.. schemas.OrderBy(x => int.Parse(versionRegex.Match(x).Groups[1].Value))];
                string filePath = Path.Combine(basePath, "Migrations", dbType, schemas.Last());

                if (File.Exists(filePath))
                {
                    try
                    {
                        version = int.Parse(GetVersionNumber(schemas[^1]));
                    }
                    catch (Exception e)
                    {
                        m_log.ErrorFormat("[MIGRATIONS]: Failed to read version information for {0} \n {1}", table, e.Message);
                    }
                }
            }
            return version;
        }

        private bool RunDbCommand(string commandText, out int returnValue)
        {
            DbConnection conn = _conn;

            returnValue = 0;
            try
            {
                using (DbTransaction transaction = conn.BeginTransaction())
                {
                    using (DbCommand cmd = conn.CreateCommand())
                    {
                        cmd.Transaction = transaction;
                        cmd.CommandText = commandText;
                        try
                        {
                            cmd.ExecuteNonQuery();
                            transaction.Commit();
                        }
                        catch (Exception e)
                        {
                            m_log.ErrorFormat("[MIGRATIONS]: Could not execute database command {0} \n {1} \n retrying...", commandText, e.Message);
                            try
                            {
                                cmd.ExecuteNonQuery();
                                transaction.Commit();
                            }
                            catch (Exception re)
                            {
                                m_log.ErrorFormat("[MIGRATIONS]: Could not execute database command {0} \n {1} \n aborting!", commandText, re.Message);
                                try
                                {
                                    m_log.ErrorFormat("[MIGRATIONS]: Attempting to roll back previous command...");
                                    transaction.Rollback();
                                    throw new Exception("Had to roll back previous command, unknown table state, please migrate manually!");
                                }
                                catch (Exception ex)
                                {
                                    m_log.ErrorFormat("[MIGRATIONS]: Could not roll back sql command {0} \n {1}", commandText, ex.Message);
                                    // Throw a tantrum anyways, cause this is really bad
                                    throw new Exception("Failed to roll back previous transaction " + commandText + " " + ex.Message);
                                }
                            }
                        }
                        cmd.Dispose();
                    }
                    transaction.Dispose();
                }
            }
            catch (DbException e)
            {
                // Catch db specific exceptions with error code
                returnValue = e.ErrorCode;
                return false;
            }
            catch (Exception ex)
            {
                // Catch everything else and just complain
                m_log.ErrorFormat("[MIGRATIONS]: Could not execute database command {0} \n {1}", commandText, ex.Message);
                returnValue = 999999;
                return false;
            }

            return true;
        }

        /// <summary>
        /// Perform migrations using new per-table system
        /// This determines what migrations to run for each table based on the table comment version and current file version of the schema
        /// Migrations are just sql scripts, one per version
        /// If no tables are found they are simply created instead of going through the lengthy migration process
        /// Multiple checks are performed and hard exceptions are thrown to prevent data corruption
        /// </summary>>
        // This is the new migration system that checks at every step if everything is going according to plan
        private void DoNewMigrations(DbConnection connection, string type)
        {
            string dbType = GetDBType(connection);
            List<string> tables = TypeToTables(dbType, type);
            string basePath = Path.GetDirectoryName(Assembly.GetEntryAssembly().Location);

            m_log.InfoFormat("[MIGRATIONS]: Performing new migrations for {0} on {1} db", type, dbType);

            if (TablesExist(connection, type))
            {
                foreach (string table in tables)
                {
                    m_log.InfoFormat("[MIGRATIONS]: Table {0}", table);

                    if (!TableExist(connection, table))
                    {
                        //m_log.DebugFormat("[MIGRATIONS]: Unable to find {0} table, skipping migrations", table);
                        //continue;

                        // Create table if it does no exist. This should create it based on latest schema version
                        m_log.InfoFormat("[MIGRATIONS]: No {0} table found, creating...", table);
                        CreateTable(connection, table);
                    }

                    // Get the table comment if present, latest schema file and attempt to detect version of table
                    int tableVersion = 0;
                    if (!dbType.Equals("SQLite"))
                        tableVersion = GetCurrentTableVersion(table);

                    int fileVersion = GetCurrentFileVersion(dbType, table);
                    int detectedVersion = CheckTableSchema.GetTableSchemaVersion(connection, dbType, table, _debug);

                    if (detectedVersion.Equals(0))
                        throw new Exception("Could not detected table version of " + table + ", table in unknown state, manual migration required!");

                    m_log.InfoFormat("[MIGRATIONS]: {0} table comment version {1}, file version {2}, detected version {3}",
                        table, tableVersion.ToString(), fileVersion.ToString(), detectedVersion.ToString());

                    if (dbType.Equals("MySQL") && !tableVersion.Equals(detectedVersion))
                    {
                        m_log.WarnFormat("[MIGRATIONS]: Detected table schema version " + detectedVersion.ToString() +
                            " does not match reported version " + tableVersion.ToString() + " for " + table + " table!");

                        // Attempt to correct the table comment if we have a detection match
                        if (detectedVersion >= 1 && tableVersion.Equals(-1))
                        {
                            string commentChange = "ALTER TABLE `" + connection.Database + "`.`" + table + "` COMMENT = 'VERSION:" + detectedVersion.ToString() + "';";
                            RunDbCommand(commentChange, out int ReturnValue);
                            if (!ReturnValue.Equals(0))
                            {
                                // Not good
                                throw new Exception("Could not change table version to " + detectedVersion.ToString() + " ErrorCode: " + ReturnValue.ToString());
                            }
                            else
                            {
                                // We can now proceed that we know what state we are in
                                m_log.InfoFormat("[MIGRATIONS]: Changed {0} table comment to version {1}", table, detectedVersion.ToString());
                                tableVersion = detectedVersion;
                            }
                        }
                    }

                    // sqlite does not support table comments, so we have to always use the detected version
                    if (dbType.Equals("SQLite"))
                    {
                        tableVersion = detectedVersion;
                        if (tableVersion.Equals(0))
                        {
                            throw new Exception("Unable to detect table version of " + table + ", no schema match found!");
                        }
                        m_log.InfoFormat("[MIGRATIONS]: SQLite has no version information for table {0}," +
                            " using detected version {1} for migrations", type, detectedVersion);
                    }

                    // Already up to date
                    if (fileVersion.Equals(tableVersion))
                    {
                        m_log.InfoFormat("[MIGRATIONS]: {0} on version {1} already up to date", table, tableVersion);
                        continue;
                    }

                    // No new migrations were run, attempt to use detection
                    if (!dbType.Equals("SQLite") && tableVersion.Equals(-1))
                    {
                        tableVersion = detectedVersion;
                        if (tableVersion.Equals(0))
                        {
                            throw new Exception("Unable to detect table version of " + table + ", no schema match found!");
                        }
                        m_log.WarnFormat("[MIGRATIONS]: Table comment has no version information for table {0}," +
                            " using detected version {1} for migrations", type, detectedVersion);
                    }

                    // File version is newer than current table, perform migrations
                    if (fileVersion > tableVersion && !tableVersion.Equals(-1))
                    {
                        List<string> schemas = GetSchemaFiles(basePath, dbType, table);

                        string filePath = Path.Combine(basePath, "Migrations", dbType, schemas[tableVersion]);
                        bool already = CheckTableSchema.PerformTableCheck(connection, table, filePath, _debug);
                        // Something is wrong, the table version is older, but the schema is up to date already
                        if (already)
                        {
                            throw new Exception("Bad version information for " + table + " on version " + tableVersion.ToString() + ", but schema already matches latest!");
                        }

                        for (int i = (tableVersion + 1); i <= fileVersion; i++)
                        {
                            m_log.InfoFormat("[MIGRATIONS]: Migrating table {0} to version {1}", table, i.ToString());

                            // Look in Migrations folder for appropriate migration file to run
                            string migrationFilePath = Path.Combine(basePath, "Migrations", dbType, dbType + "_" + table + "_" + i.ToString() + ".migration");

                            if (!File.Exists(migrationFilePath))
                            {
                                throw new Exception("No migration file to bring " + table + " to version " + i.ToString() + "!");
                            }
                            else
                            {
                                // Since they are sql files they can be imported as is
                                string migration = File.ReadAllText(migrationFilePath);

                                // Run migration file sql
                                RunDbCommand(migration, out int ReturnValue);
                                if (!ReturnValue.Equals(0))
                                {
                                    throw new Exception("Failed to run migration for " + table + " ErrorCode: " + ReturnValue.ToString());
                                }

                                // On success we change table comment
                                // again sqlite has no comments :(
                                if (dbType.Equals("MySQL"))
                                {
                                    string commentChange = "ALTER TABLE `" + connection.Database + "`.`" + table + "` COMMENT = 'VERSION:" + i.ToString() + "';";
                                    RunDbCommand(commentChange, out int ReturnValue2);
                                    if (!ReturnValue2.Equals(0))
                                    {
                                        throw new Exception("Could not change table version to " + i.ToString() + " ErrorCode: " + ReturnValue2.ToString());
                                    }
                                }
                            }
                        }

                        // Fetch table version again to check
                        // for sqlite we have to do a schema check again, maybe should do for both?
                        int newTableVersion = (dbType.Equals("MySQL")) ? GetCurrentTableVersion(table) : CheckTableSchema.GetTableSchemaVersion(connection, dbType, table);

                        if (newTableVersion.Equals(fileVersion))
                        {
                            // Table versions seem to match, but let's make sure it is to schema
                            filePath = Path.Combine(basePath, "Migrations", dbType, schemas[^1]);
                            bool done = CheckTableSchema.PerformTableCheck(_conn, table, filePath, _debug);
                            if (done)
                                m_log.InfoFormat("[MIGRATIONS]: Successfully migrated {0} to version {1}", table, fileVersion);
                            else
                            {
                                System.Environment.Exit(1);
                                throw new Exception("Migrations check failed for " + table + " Schema does not match!");
                            }
                        }
                        else
                        {
                            throw new Exception("Version mismatch detected for " + table + " version " + newTableVersion.ToString() + " should be " + fileVersion.ToString());
                        }
                    }
                }
                m_log.InfoFormat("[MIGRATIONS]: {0} migrations completed!", type);
            }
            else
            {
                m_log.InfoFormat("[MIGRATIONS]: No tables found for {0}, creating...", type);
                CreateTables(connection, dbType, type);
                m_log.InfoFormat("[MIGRATIONS]: Running one more check for {0}", type);
                MigrationCheck(connection, dbType, type);
                // If none of this has thrown an exception yet we should be good to go
                m_log.InfoFormat("[MIGRATIONS]: {0} migrations completed!", type);
            }
        }

        /// <summary>
        /// Called by modules to perform migrations
        /// </summary>
        public void Update()
        {
            // Simplified call to new system
            DoNewMigrations(_conn, _type);
        }

        /// <summary>
        /// Converting the type calls we get to actual tables
        /// </summary>
        /// <param name="type"></param>
        /// <returns></returns>
        public static List<string> TypeToTables(string dbType, string type)
        {
            string basePath = Path.GetDirectoryName(Assembly.GetEntryAssembly().Location);
            string filePath = Path.Combine(basePath, "Migrations", dbType + ".xml");

            if (File.Exists(filePath))
            {
                string xml = File.ReadAllText(filePath);
                Dictionary<string, List<string>> parsed = [];
                XDocument doc = XDocument.Parse(xml);

                XElement debug = doc.Root.Element("Debug");
                if (debug != null)
                    if (bool.TryParse(debug.Attribute("value").Value, out _debug))
                    {
                        m_log.DebugFormat("[MIGRATIONS]: Debug set.");
                        debug.Remove();
                    }
                    else
                        m_log.DebugFormat("[MIGRATIONS]: Debug not set.");


                if (_debug)
                    m_log.DebugFormat("[MIGRATIONS]: Found {0} as store table map override, attempting read", filePath);

                if (doc.Root.Descendants("Store").Any())
                {
                    foreach (XElement item in doc.Root.Descendants("Store"))
                    {
                        string key = item.Attribute("key").Value;

                        List<string> values = item.Elements("Table").Select(v => v.Value).ToList();
                        parsed[key] = values;

                        if (_debug)
                        {
                            Console.ForegroundColor = ConsoleColor.Magenta;
                            Console.Write(key + " mapped to: ");
                            Console.ForegroundColor = ConsoleColor.White;
                            foreach (string table in parsed[key])
                            {
                                Console.Write(table + ' ');
                            }
                            Console.WriteLine();
                        }
                    }

                    SQLite_typeToTablesMap = (dbType.Equals("SQLite")) ? parsed : SQLite_typeToTablesMap;
                    MySQL_typeToTablesMap = (dbType.Equals("MySQL")) ? parsed : MySQL_typeToTablesMap;
                    PGSQL_typeToTablesMap = (dbType.Equals("PGSQL")) ? parsed : PGSQL_typeToTablesMap;
                }
                else
                {
                    m_log.ErrorFormat("[MIGRATIONS]: Could not parse {0}\nNo elements found in structure", filePath);
                }
            }

            typeToTablesMap =
                dbType.Equals("MySQL") ? MySQL_typeToTablesMap :
                dbType.Equals("SQLite") ? SQLite_typeToTablesMap :
                dbType.Equals("PGSQL") ? PGSQL_typeToTablesMap :
                null;

            List<string> tablesToCheck = [];

            if (typeToTablesMap.TryGetValue(type, out List<string> tables))
            {
                tablesToCheck = tables;
            }
            return tablesToCheck;
        }

        /// <summary>
        /// Test if a given migration has all the required tables to perform migrations on
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="type"></param>
        /// <returns></returns>
        private static bool TablesExist(DbConnection conn, string type)
        {
            string dbType = GetDBType(conn);
            List<string> existingTables = [];
            List<string> tables = TypeToTables(dbType, type);

            foreach (string table in tables)
            {
                if (TableExist(conn, table))
                    existingTables.Add(table);                    
            }

            if (existingTables.Equals(tables) || existingTables.Count > 0)
                return true;
            else if (existingTables.Count.Equals(0))
                return false;

            return true;
        }

        /// <summary>
        /// Test if a table exists
        /// </summary>
        /// <param name="conn"></param>
        /// <param name="table"></param>
        /// <returns></returns>
        private static bool TableExist(DbConnection conn, string table)
        {
            string dbType = GetDBType(conn);
            string query =
                dbType.Equals("MySQL") ? "SELECT CASE WHEN EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = '" + conn.Database + "' AND table_name = '" + table + "') THEN 1 ELSE 0 END;" :
                dbType.Equals("SQLite") ? "SELECT CASE WHEN EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = '" + table + "') THEN 1 ELSE 0 END;" :
                dbType.Equals("PGSQL") ? "SELECT CASE WHEN EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = '" + table + "') THEN 1 ELSE 0 END;" :
                null;

            using DbCommand cmd = conn.CreateCommand();
            try
            {
                cmd.CommandText = query;
                object exists = cmd.ExecuteScalar();
                if (exists.GetType() == typeof(int))
                {
                    bool tablaExists = (int)cmd.ExecuteScalar() == 1;
                    return tablaExists;
                }
                else if (exists.GetType() == typeof(long))
                {
                    bool tablaExists = (int)(long)cmd.ExecuteScalar() == 1;
                    return tablaExists;
                }
                return false;
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[MIGRATIONS]: Could not determine if table {0} exists \n {1}", table, e.Message);
                return false;
            }
        }

        /// <summary>
        /// Checks all tables of a migration type to be up to date according to latest schema
        /// </summary>
        /// <param name="connection"></param>
        /// <param name="type"></param>
        /// <exception cref="Exception"></exception>
        private void MigrationCheck(DbConnection connection, string dbType, string type)
        {
            m_log.DebugFormat("[MIGRATIONS CHECK]: Checking {0} database table schema!", dbType);

            bool check = CheckTableSchema.Check(connection, dbType, type, _debug);

            if (!check)
            {
                throw new Exception("Migrations check failed for " + _type + " Please fix the tables!");
            }
        }

        /// <summary>
        /// Helper since we have multiple database types to return the string representation of that database type
        /// </summary>
        /// <param name="conn"></param>
        /// <returns></returns>
        /// <exception cref="Exception"></exception>
        public static string GetDBType(DbConnection conn)
        {
            DbProviderFactory factory = DbProviderFactories.GetFactory(conn);
            string providerName = factory.GetType().Name;
            string dbType = string.Empty;

            if (providerName.Contains("MySql", StringComparison.OrdinalIgnoreCase))
                dbType = "MySQL";
            else if (providerName.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
                dbType = "PGSQL";
            else if (providerName.Contains("SQLite", StringComparison.OrdinalIgnoreCase))
                dbType = "SQLite";

            if (string.IsNullOrEmpty(dbType))
            {
                throw new Exception("Migrations check failed for " + conn.Database + " Could not determine type of database");
            }

            return dbType;
        }

        private static string GetVersionNumber(string input)
        {
            if (!string.IsNullOrEmpty(input))
            {
                Match match = Regex.Match(input, @"_(\d+)\.schema$");
                return match.Groups[1].Value;
            }
            return string.Empty;
        }

        public static string[] ParseCsvLine(string line)
        {
            //Regex CSVParser = new Regex(",(?=(?:[^\']*\'[^\']*\')*(?![^\']*\'))");
            Regex CSVParser = new Regex(",(?:(?<=\\))|(?<![)'\\w\\s]))\\s*\\s*(?![^']*'[^']*$|[^()]*\\))");
            string[] fields = CSVParser.Split(line);
            return fields;
        }

        public static string MySQL_ParseIndex(string line)
        {
            string index = string.Empty;
            string[] indexParts = line.Split(',');
            bool unique = indexParts[1] == "0";
            string indexName = indexParts[2];
            string indexColumn = indexParts[3];

            if (indexName.Equals("PRIMARY"))
            {
                if (indexColumn.Contains('|'))
                {
                    string[] indexColumns = indexColumn.Split('|');
                    index = "PRIMARY KEY(`" + string.Join("`,`", indexColumns) + "`)";
                }
                else
                    index = "PRIMARY KEY(`" + indexColumn + "`)";
            }
            else
            {
                string[] indexColumns = indexColumn.Split('|');
                List<string> columns = [];
                foreach (string column in indexColumns)
                {
                    columns.Add("`" + column + "`");
                }
                if (unique)
                    index = "UNIQUE KEY " + indexName + " (" + string.Join(",", columns.ToArray()) + ")";
                else
                    index = "KEY " + indexName + " (" + string.Join(",", columns.ToArray()) + ")";
            }

            return index;
        }

        public static string MySQL_ParseExtra(string line, string table)
        {
            string extra = string.Empty;
            string[] parts = line.Split(',');

            string field = parts[2];
            string type = parts[3];
            string size = parts[4];
            string signed = parts[5];
            string defaultval = parts[6];

            StringBuilder sb = new StringBuilder();

            sb.AppendLine("ALTER TABLE " + table + " MODIFY COLUMN " + field + " " + type + "(" + size+ ") " + signed + " AUTO_INCREMENT;");

            if (!string.IsNullOrEmpty(defaultval))
                sb.AppendLine("ALTER TABLE " + table + " AUTO_INCREMENT=" + defaultval + ";");

            extra = sb.ToString();

            return extra;
        }

        public static string SQLite_ParseIndex(string table, string line)
        {
            string index = string.Empty;
            string[] indexParts = line.Split(',');
            bool unique = indexParts[1] == "0";
            string indexName = indexParts[2];
            string indexColumn = indexParts[3];

            if (indexName.Equals("PRIMARY"))
            {
                if (indexColumn.Contains('|'))
                {
                    string[] indexColumns = indexColumn.Split('|');
                    index = "PRIMARY KEY(`" + string.Join("`,`", indexColumns) + "`)";
                }
                else
                    index = "PRIMARY KEY(`" + indexColumn + "`)";
            }
            else
            {
                string[] indexColumns = indexColumn.Split('|');
                List<string> columns = [];
                foreach (string column in indexColumns)
                {
                    columns.Add("`" + column + "`");
                }
                if (unique)
                    index = "CREATE UNIQUE INDEX " + indexName + " ON " + table + "(" + string.Join(",", columns.ToArray()) + ");";
                else
                    index = "CREATE INDEX " + indexName + " ON " + table + "(" + string.Join(",", columns.ToArray()) + ");";
            }

            return index;
        }

        public static string PGSQL_ParseIndex(string table, string line)
        {
            string index = string.Empty;
            string[] indexParts = line.Split(',');
            bool unique = indexParts[1] == "0";
            string indexName = indexParts[2];
            string indexType = indexParts[3];
            string indexColumn = indexParts[4];

            string[] indexColumns = indexColumn.Split('|');
            List<string> columns = [];

            foreach (string column in indexColumns)
            {
                columns.Add("\"" + column + "\"");
            }

            index = "ALTER TABLE " + table + " ADD ";

            if (indexType.Equals("PRIMARY"))
            {
                index = "ALTER TABLE " + table + " ADD CONSTRAINT " + indexName + " PRIMARY KEY(`" + string.Join(',', [.. columns]) + "`) NOT DEFERRABLE INITIALLY IMMEDIATE;";
            }
            else
            {
                if (!unique)
                    index = "CREATE INDEX IF NOT EXISTS " + indexName + " ON " + table + " USING btree(" + string.Join(',', [.. columns]) + " ASC NULLS LAST);";
            }

            return index;
        }

        private delegate void FlushProc();
    }
    public class NaturalComparer : IComparer<string>
    {
        public int Compare(string x, string y)
        {
            Regex regex = new Regex(@"\d+");
            Match matchX = regex.Match(x);
            Match matchY = regex.Match(y);

            if (matchX.Success && matchY.Success)
            {
                int numX = int.Parse(matchX.Value);
                int numY = int.Parse(matchY.Value);
                return numX.CompareTo(numY);
            }
            else
            {
                return x.CompareTo(y);
            }
        }
    }
}
