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
using System.Reflection;
using log4net;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace OpenSim.Data.PGSQL
{
    public class PGSQLEstateStore : IEstateDataStore
    {
        private const string _migrationStore = "EstateStore";

        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private PGSQLManager _Database;
        private string m_connectionString;
        private FieldInfo[] _Fields;
        private Dictionary<string, FieldInfo> _FieldMap = new Dictionary<string, FieldInfo>();

        #region Public methods

        public PGSQLEstateStore()
        {
        }

        public PGSQLEstateStore(string connectionString)
        {
            Initialise(connectionString);
        }

        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }

        /// <summary>
        /// Initialises the estatedata class.
        /// </summary>
        /// <param name="connectionString">connectionString.</param>
        public void Initialise(string connectionString)
        {
            if (!string.IsNullOrEmpty(connectionString))
            {
                m_connectionString = connectionString;
                _Database = new PGSQLManager(connectionString);
            }

            //Migration settings
            using (NpgsqlConnection conn = new(m_connectionString))
            {
                conn.Open();
                Migration m = new(conn, GetType().Assembly, "EstateStore");
                m.Update();
            }

            //Interesting way to get parameters! Maybe implement that also with other types
            Type t = typeof(EstateSettings);
            _Fields = t.GetFields(BindingFlags.NonPublic |
                                  BindingFlags.Instance |
                                  BindingFlags.DeclaredOnly);

            foreach (FieldInfo f in _Fields)
            {
                if (f.Name.Substring(0, 2) == "m_")
                    _FieldMap[f.Name.Substring(2)] = f;
            }
        }

        /// <summary>
        /// Loads the estate settings.
        /// </summary>
        /// <param name="regionID">region ID.</param>
        /// <returns></returns>
        public EstateSettings LoadEstateSettings(UUID regionID, bool create)
        {
            EstateSettings es = new();

            string query = "SELECT \"estate_settings\".\"" + string.Join("\", \"estate_settings\".\"", FieldList) +
                         "\" FROM \"estate_map\" LEFT JOIN \"estate_settings\" on \"estate_map\".\"EstateID\" = \"estate_settings\".\"EstateID\" " +
                         "WHERE \"estate_settings\".\"EstateID\" IS NOT NULL AND \"RegionID\" = :RegionID";

            bool insertEstate = false;

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            cmd.Parameters.Add(_Database.CreateParameter("RegionID", regionID));
            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            if (reader.Read())
            {
                foreach (string name in FieldList)
                {
                    FieldInfo f = _FieldMap[name];
                    object v = reader[name];
                    if (f.FieldType == typeof(bool))
                    {
                        f.SetValue(es, v);
                    }
                    else if (f.FieldType == typeof(UUID))
                    {
                        UUID estUUID = UUID.Zero;

                        UUID.TryParse(v.ToString(), out estUUID);

                        f.SetValue(es, estUUID);
                    }
                    else if (f.FieldType == typeof(string))
                    {
                        f.SetValue(es, v.ToString());
                    }
                    else if (f.FieldType == typeof(UInt32))
                    {
                        f.SetValue(es, Convert.ToUInt32(v));
                    }
                    else if (f.FieldType == typeof(Single))
                    {
                        f.SetValue(es, Convert.ToSingle(v));
                    }
                    else
                        f.SetValue(es, v);
                }
            }
            else
            {
                insertEstate = true;
            }

            if (insertEstate && create)
            {
                DoCreate(es);
                LinkRegion(regionID, (int)es.EstateID);
            }

            LoadBanList(es);

            es.EstateManagers = LoadUUIDList(es.EstateID, "estate_managers");
            es.EstateAccess = LoadUUIDList(es.EstateID, "estate_users");
            es.EstateGroups = LoadUUIDList(es.EstateID, "estate_groups");

            //Set event
            es.OnSave += StoreEstateSettings;
            return es;
        }

        public EstateSettings CreateNewEstate(int estateID)
        {
            EstateSettings es = new();
            
            es.OnSave += StoreEstateSettings;
            es.EstateID = Convert.ToUInt32(estateID);

            DoCreate(es);

            LoadBanList(es);

            es.EstateManagers = LoadUUIDList(es.EstateID, "estate_managers");
            es.EstateAccess = LoadUUIDList(es.EstateID, "estate_users");
            es.EstateGroups = LoadUUIDList(es.EstateID, "estate_groups");

            return es;
        }

        private void DoCreate(EstateSettings es)
        {
            List<string> names = new(FieldList);

            // Remove EstateID and use AutoIncrement
            if (es.EstateID < 100)
                names.Remove("EstateID");

            string query = "INSERT INTO \"estate_settings\" (\"" + 
                         string.Join("\",\"", names.ToArray()) +"\") VALUES ( :" +
                         string.Join(", :", names.ToArray()) + " )";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand insertCommand = new(query, conn);
            
            foreach (string name in names)
            {
                insertCommand.Parameters.Add(_Database.CreateParameter("" + name, _FieldMap[name].GetValue(es)));
            }
            //NpgsqlParameter idParameter = new NpgsqlParameter("ID", SqlDbType.Int);
            //idParameter.Direction = ParameterDirection.Output;
            //insertCommand.Parameters.Add(idParameter);
            conn.Open();

            if (insertCommand.ExecuteNonQuery() > 0 && es.EstateID < 100)
            {
                // Only get Auto ID if we actually used it
                insertCommand.CommandText = "Select cast(lastval() AS int) AS ID ;";

                using (NpgsqlDataReader result = insertCommand.ExecuteReader())
                {
                    if (result.Read())
                    {
                        es.EstateID = (uint)result.GetInt32(0);
                    }
                }
            }

            //TODO check if this is needed??
            es.Save();
        }

        /// <summary>
        /// Stores the estate settings.
        /// </summary>
        /// <param name="es">estate settings</param>
        public void StoreEstateSettings(EstateSettings es)
        {
            List<string> names = new(FieldList);

            names.Remove("EstateID");

            string query = "UPDATE \"estate_settings\" SET ";

            foreach (string name in names)
            {
                query += "\"" + name + "\" = :" + name + ", ";
            }

            query = query.Remove(query.LastIndexOf(","));
            query += " WHERE \"EstateID\" = :EstateID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            foreach (string name in names)
            {
                cmd.Parameters.Add(_Database.CreateParameter("" + name, _FieldMap[name].GetValue(es)));
            }

            cmd.Parameters.Add(_Database.CreateParameter("EstateID", es.EstateID));
            conn.Open();
            cmd.ExecuteNonQuery();

            SaveBanList(es);
            SaveUUIDList(es.EstateID, "estate_managers", es.EstateManagers);
            SaveUUIDList(es.EstateID, "estate_users", es.EstateAccess);
            SaveUUIDList(es.EstateID, "estate_groups", es.EstateGroups);
        }

        #endregion

        #region Private methods

        private string[] FieldList
        {
            get { return new List<string>(_FieldMap.Keys).ToArray(); }
        }

        private void LoadBanList(EstateSettings es)
        {
            es.ClearBans();

            string query = "SELECT \"EstateID\", \"bannedUUID\", \"bannedIp\", \"bannedIpHostMask\", \"bannedNameMask\", \"banningUUID\", " +
                "\"banTime\" FROM \"estateban\" WHERE \"EstateID\" = :EstateID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            cmd.Parameters.Add(_Database.CreateParameter("EstateID", (int)es.EstateID));
            
            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                EstateBan eb = new()
                {
                    EstateID = es.EstateID,
                    BannedUserID = new UUID((Guid)reader["bannedUUID"]), //uuid;
                    BanningUserID = new UUID((Guid)reader["banningUUID"]), //uuid;
                    BanTime = Convert.ToInt32(reader["banTime"]),
                    BannedHostAddress = "0.0.0.0",
                    BannedHostIPMask = "0.0.0.0"
                };
                es.AddBan(eb);
            }
        }

        private UUID[] LoadUUIDList(uint estateID, string table)
        {
            List<UUID> uuids = [];

            string query = $"SELECT \"uuid\" FROM \"{table}\" WHERE \"EstateID\" = :EstateID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            cmd.Parameters.Add(_Database.CreateParameter("EstateID", (int)estateID));

            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                uuids.Add(new UUID((Guid)reader["uuid"])); //uuid);
            }

            return uuids.ToArray();
        }

        private void SaveBanList(EstateSettings es)
        {
            string deleteQuery = "DELETE FROM \"estateban\" WHERE \"EstateID\" = :EstateID";
        
            string insertQuery = "INSERT INTO \"estateban\" (\"EstateID\", \"bannedUUID\", \"bannedIp\", \"bannedIpHostMask\", " +
                               "\"bannedNameMask\", \"banningUUID\", \"banTime\") " +
                               "VALUES (:EstateID, :bannedUUID, '', '', '', :banningUUID, :banTime)";
        
            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();
            using NpgsqlTransaction transaction = conn.BeginTransaction();
        
            // Delete first
            using (NpgsqlCommand delete = new(deleteQuery, conn, transaction))
            {
                delete.Parameters.AddWithValue("EstateID", (int)es.EstateID);
                delete.ExecuteNonQuery();
            }
        
            // Insert after
            using (NpgsqlCommand insert = new(insertQuery, conn, transaction))
            {
                NpgsqlParameter pEstateId = insert.Parameters.Add("EstateID", NpgsqlDbType.Integer);
                NpgsqlParameter pBanned = insert.Parameters.Add("bannedUUID", NpgsqlDbType.Uuid);
                NpgsqlParameter pBanning = insert.Parameters.Add("banningUUID", NpgsqlDbType.Uuid);
                NpgsqlParameter pBanTime = insert.Parameters.Add("banTime", NpgsqlDbType.Integer);
        
                foreach (EstateBan b in es.EstateBans)
                {
                    pEstateId.Value = (int)es.EstateID;
                    pBanned.Value = b.BannedUserID.Guid;
                    pBanning.Value = b.BanningUserID.Guid;
                    pBanTime.Value = b.BanTime;
        
                    insert.ExecuteNonQuery();
                }
            }
        
            transaction.Commit();
        }

        private void SaveUUIDList(uint estateID, string table, UUID[] data)
        {
            string deleteQuery = $"DELETE FROM \"{table}\" WHERE \"EstateID\" = :EstateID";

            string insertQuery = $"INSERT INTO \"{table}\" (\"EstateID\", \"uuid\") VALUES ( :EstateID, :uuid )";

            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();
            using NpgsqlTransaction transaction = conn.BeginTransaction();

            using (NpgsqlCommand delete = new(deleteQuery, conn, transaction))
            {
                delete.Parameters.AddWithValue("EstateID", (int)estateID);
                delete.ExecuteNonQuery();
            }

            using (NpgsqlCommand insert = new(insertQuery, conn, transaction))
            { 
                foreach (UUID uuid in data)
                {
                    insert.Parameters.Clear();
                    insert.Parameters.Add(_Database.CreateParameter("EstateID", (int)estateID));
                    insert.Parameters.Add(_Database.CreateParameter("uuid", uuid));
                    insert.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }

        public EstateSettings LoadEstateSettings(int estateID)
        {
            EstateSettings es = new();
            string query = "SELECT \"" + string.Join("\", \"", FieldList) + "\" " +
                         "FROM \"estate_settings\" WHERE \"EstateID\" = :EstateID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            conn.Open();

            cmd.Parameters.AddWithValue("EstateID", estateID);

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            if (reader.Read())
            {
                foreach (string name in FieldList)
                {
                    FieldInfo f = _FieldMap[name];
                    object v = reader[name];
                    if (f.FieldType == typeof(bool))
                    {
                        f.SetValue(es, Convert.ToInt32(v) != 0);
                    }
                    else if (f.FieldType == typeof(UUID))
                    {
                        f.SetValue(es, new UUID((Guid)v)); // uuid);
                    }
                    else if (f.FieldType == typeof(string))
                    {
                        f.SetValue(es, v.ToString());
                    }
                    else if (f.FieldType == typeof(UInt32))
                    {
                        f.SetValue(es, Convert.ToUInt32(v));
                    }
                    else if (f.FieldType == typeof(Single))
                    {
                        f.SetValue(es, Convert.ToSingle(v));
                    }
                    else
                        f.SetValue(es, v);
                }
            }
            
            LoadBanList(es);

            es.EstateManagers = LoadUUIDList(es.EstateID, "estate_managers");
            es.EstateAccess = LoadUUIDList(es.EstateID, "estate_users");
            es.EstateGroups = LoadUUIDList(es.EstateID, "estate_groups");

            //Set event
            es.OnSave += StoreEstateSettings;
            return es;

        }

        public List<EstateSettings> LoadEstateSettingsAll()
        {
            List<EstateSettings> allEstateSettings = [];

            List<int> allEstateIds = GetEstatesAll();

            foreach (int estateId in allEstateIds)
                allEstateSettings.Add(LoadEstateSettings(estateId));

            return allEstateSettings;
        }

        public List<int> GetEstates(string search)
        {
            List<int> result = [];
            string query = "SELECT \"EstateID\" FROM \"estate_settings\" WHERE LOWER(\"EstateName\") = LOWER(:EstateName)";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            conn.Open();
            cmd.Parameters.AddWithValue("EstateName", search);

            using NpgsqlDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                result.Add(Convert.ToInt32(reader["EstateID"]));
            }
            reader.Close();

            return result;
        }

        public List<int> GetEstatesAll()
        {
            List<int> result = [];
            string query = "SELECT \"EstateID\" FROM \"estate_settings\"";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                result.Add(Convert.ToInt32(reader["EstateID"]));
            }
            reader.Close();

            return result;
        }

        public List<int> GetEstatesByOwner(UUID ownerID)
        {
            List<int> result = [];
            string query = "SELECT \"EstateID\" FROM \"estate_settings\" WHERE \"EstateOwner\" = :EstateOwner";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            conn.Open();

            cmd.Parameters.AddWithValue("EstateOwner", ownerID.Guid);

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                result.Add(Convert.ToInt32(reader["EstateID"]));
            }
            reader.Close();

            return result;
        }

        public bool LinkRegion(UUID regionID, int estateID)
        {
            string deleteQuery = "DELETE FROM \"estate_map\" WHERE \"RegionID\" = :RegionID";
            string insertQuery = "INSERT INTO \"estate_map\" VALUES (:RegionID, :EstateID)";

            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();

            NpgsqlTransaction transaction = conn.BeginTransaction();

            try
            {
                using (NpgsqlCommand cmd = new(deleteQuery, conn))
                {
                    cmd.Transaction = transaction;
                    cmd.Parameters.AddWithValue("RegionID", regionID.Guid);

                    cmd.ExecuteNonQuery();
                }

                using (NpgsqlCommand cmd = new(insertQuery, conn))
                {
                    cmd.Transaction = transaction;
                    cmd.Parameters.AddWithValue("RegionID", regionID.Guid);
                    cmd.Parameters.AddWithValue("EstateID", estateID);

                    int ret = cmd.ExecuteNonQuery();

                    if (ret != 0)
                        transaction.Commit();
                    else
                        transaction.Rollback();

                    return (ret != 0);
                }
            }
            catch (Exception ex)
            {
                m_log.ErrorFormat("[REGION DB]: LinkRegion failed: {0}", ex.Message);
                transaction.Rollback();
            }
            return false;
        }

        public List<UUID> GetRegions(int estateID)
        {
            List<UUID> result = [];
            string query = "SELECT \"RegionID\" FROM \"estate_map\" WHERE \"EstateID\" = :EstateID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            conn.Open();
            
            cmd.Parameters.AddWithValue("EstateID", estateID);

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                result.Add(DBGuid.FromDB(reader["RegionID"]));
            }
            reader.Close();

            return result;
        }

        public bool DeleteEstate(int estateID)
        {
            // TODO: Implementation!
            return false;
        }
        #endregion
    }
}
