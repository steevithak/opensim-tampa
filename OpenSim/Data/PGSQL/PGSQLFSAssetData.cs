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
using Npgsql;
using NpgsqlTypes;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Framework.Console;
using System;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using System.Text.RegularExpressions;

namespace OpenSim.Data.PGSQL
{
    public class PGSQLFSAssetData : IFSAssetDataPlugin
    {
        private const string _migrationStore = "FSAssetStore";
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        private long m_ticksToEpoch;

        private PGSQLManager m_database;
        private string m_connectionString;

        public PGSQLFSAssetData()
        {
        }

        public void Initialise(string connect, string realm, int UpdateAccessTime)
        {
            DaysBetweenAccessTimeUpdates = UpdateAccessTime;

            m_ticksToEpoch = new System.DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

            m_connectionString = connect;
            m_database = new PGSQLManager(m_connectionString);

            //New migration to check for DB changes
            m_database.CheckMigration(_migrationStore);
        }

        public void Initialise()
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// Number of days that must pass before we update the access time on an asset when it has been fetched
        /// Config option to change this is "DaysBetweenAccessTimeUpdates"
        /// </summary>
        private int DaysBetweenAccessTimeUpdates = 0;

        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }
        
        #region IPlugin Members

        public string Version { get { return "1.0.0.0"; } }

        public void Dispose() { }

        public string Name
        {
            get { return "PGSQL FSAsset storage engine"; }
        }

        #endregion

        #region IFSAssetDataPlugin Members

        public AssetMetadata Get(string id, out string hash)
        {
            hash = string.Empty;
            AssetMetadata meta = null;
            UUID uuid = new(id);

            string query = "SELECT \"id\", \"type\", \"hash\", \"create_time\", \"access_time\", \"asset_flags\" FROM \"fsassets\" WHERE \"id\" = :id";

            using NpgsqlConnection dbcon = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, dbcon);
            
            dbcon.Open();
            cmd.Parameters.Add(m_database.CreateParameter("id", uuid));

            using NpgsqlDataReader reader = cmd.ExecuteReader(CommandBehavior.Default);

            if (reader.Read())
            {
                hash = reader["hash"].ToString();
                meta = new()
                {
                    ID = id,
                    FullID = uuid,
                    Name = string.Empty,
                    Description = string.Empty,
                    Type = (sbyte)Convert.ToInt32(reader["type"]),
                    ContentType = SLUtil.SLAssetTypeToContentType((sbyte)Convert.ToInt32(reader["type"])),
                    CreationDate = Util.ToDateTime(Convert.ToInt32(reader["create_time"])),
                    Flags = (AssetFlags)Convert.ToInt32(reader["asset_flags"])
                };

                UpdateAccessTime(Convert.ToInt32(reader["access_time"]), uuid);
            }

            return meta;
        }

        private void UpdateAccessTime(int AccessTime, UUID id)
        {
            // Reduce DB work by only updating access time if asset hasn't recently been accessed
            // 0 By Default, Config option is "DaysBetweenAccessTimeUpdates"
            if (DaysBetweenAccessTimeUpdates > 0 && (DateTime.UtcNow - Utils.UnixTimeToDateTime(AccessTime)).TotalDays < DaysBetweenAccessTimeUpdates)
                return;

            string query = "UPDATE \"fsassets\" SET \"access_time\" = :access_time WHERE \"id\" = :id";

            using NpgsqlConnection dbcon = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, dbcon);

            dbcon.Open();
            int now = (int)((System.DateTime.UtcNow.Ticks - m_ticksToEpoch) / 10000000);
            cmd.Parameters.Add(m_database.CreateParameter("id", id));
            cmd.Parameters.Add(m_database.CreateParameter("access_time", now));
            cmd.ExecuteNonQuery();
        }

        public bool Store(AssetMetadata meta, string hash)
        {
            bool found = false;
            try
            {
                AssetMetadata existingAsset = Get(meta.ID, out string oldhash);

                string query = "UPDATE \"fsassets\" SET \"access_time\" = :access_time WHERE \"id\" = :id";
                if (existingAsset == null)
                {
                   query = "INSERT INTO \"fsassets\" (\"id\", \"type\", \"hash\", \"asset_flags\", \"create_time\", \"access_time\") " +
                           "VALUES ( :id, :type, :hash, :asset_flags, :create_time, :access_time)";

                   found = true;
                }

                using NpgsqlConnection dbcon = new(m_connectionString);
                using NpgsqlCommand cmd = new(query, dbcon);
                
                dbcon.Open();
                int now = (int)((System.DateTime.UtcNow.Ticks - m_ticksToEpoch) / 10000000);
                cmd.Parameters.Add(m_database.CreateParameter("id", meta.FullID));
                cmd.Parameters.Add(m_database.CreateParameter("type", meta.Type));
                cmd.Parameters.Add(m_database.CreateParameter("hash", hash));
                cmd.Parameters.Add(m_database.CreateParameter("asset_flags", Convert.ToInt32(meta.Flags)));
                cmd.Parameters.Add(m_database.CreateParameter("create_time", now));
                cmd.Parameters.Add(m_database.CreateParameter("access_time", now));
                found = cmd.ExecuteNonQuery() > 0;
            }
            catch(Exception e)
            {
                m_log.Error($"[PGSQL FSASSETS] Failed to store asset with ID {meta.ID}");
                m_log.Error(e.ToString());
                return false;
            }
            return found;
        }

        /// <summary>
        /// Check if the assets exist in the database.
        /// </summary>
        /// <param name="uuids">The asset UUID's</param>
        /// <returns>For each asset: true if it exists, false otherwise</returns>
        public bool[] AssetsExist(UUID[] uuids)
        {
            if (uuids.Length == 0)
                return [];

            HashSet<UUID> exists = [];

            string query = "SELECT \"id\" from \"fsassets\" WHERE \"id\" = ANY( :ids )";

            using NpgsqlConnection dbcon = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, dbcon);
            
            dbcon.Open();
            cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
            {
                Value = Array.ConvertAll(uuids, u => u.Guid)
            });

            using NpgsqlDataReader reader = cmd.ExecuteReader(CommandBehavior.Default);

            while (reader.Read())
            {
                UUID id = DBGuid.FromDB(reader["id"]);
                exists.Add(id);
            }

            bool[] results = new bool[uuids.Length];
            for (int i = 0; i < uuids.Length; i++)
                results[i] = exists.Contains(uuids[i]);
            return results;
        }

        public int Count()
        {
            int count = 0;
            string query = "SELECT COUNT(*) AS count FROM \"fsassets\"";

            using NpgsqlConnection dbcon = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, dbcon);
            
            dbcon.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            reader.Read();
            count = Convert.ToInt32(reader["count"]);
            reader.Close();

            return count;
        }

        public bool Delete(string id)
        {
            string query = "DELETE FROM \"fsassets\" WHERE \"id\" = :id";

            using NpgsqlConnection dbcon = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, dbcon);

            dbcon.Open();
            cmd.Parameters.Add(m_database.CreateParameter("id", new UUID(id)));
            cmd.ExecuteNonQuery();

            return true;
        }

        public void Import(string conn, string table, int start, int count, bool force, FSStoreDelegate store)
        {
            int imported = 0;
            
            if (!Regex.IsMatch(table, @"^\w+$"))
                throw new ArgumentException($"Invalid table name: {table}");
            
            string query = $"SELECT * FROM {table} ORDER BY \"id\"";
            if (count != -1)
                query += " LIMIT :count OFFSET :start";

            try
            {
                using NpgsqlConnection remote = new(conn);
                using NpgsqlCommand cmd = new(query, remote);

                remote.Open();

                if (count != -1)
                {
                    cmd.Parameters.Add(m_database.CreateParameter("start", start));
                    cmd.Parameters.Add(m_database.CreateParameter("count", count));
                }

                MainConsole.Instance.Output("Querying database");
                MainConsole.Instance.Output("Reading data");

                using NpgsqlDataReader reader = cmd.ExecuteReader(CommandBehavior.Default);

                while (reader.Read())
                {
                    if ((imported % 100) == 0)
                        MainConsole.Instance.Output($"{imported} assets imported so far");

                    AssetBase asset = new();
                    AssetMetadata meta = new()
                    {
                        ID = reader["id"].ToString(),
                        FullID = new UUID(reader["id"].ToString()),
                        Name = string.Empty,
                        Description = string.Empty,
                        Type = (sbyte)Convert.ToInt32(reader["assetType"]),
                        ContentType = SLUtil.SLAssetTypeToContentType((sbyte)Convert.ToInt32(reader["assetType"])),
                        CreationDate = Util.ToDateTime(Convert.ToInt32(reader["create_time"]))
                    };

                    asset.Metadata = meta;
                    asset.Data = (byte[])reader["data"];

                    store(asset, force);

                    imported++;
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[PGSQL FSASSETS]: Error importing assets: {0}", e.Message.ToString());
                return;
            }

            MainConsole.Instance.Output($"Import done, {imported} assets imported");
        }

        #endregion
    }
}
