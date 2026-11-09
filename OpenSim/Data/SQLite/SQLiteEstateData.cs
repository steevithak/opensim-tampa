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
using System.Reflection;
using log4net;
using System.Data.SQLite;

using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;

namespace OpenSim.Data.SQLite
{
    public class SQLiteEstateStore : IEstateDataStore
    {
        private static readonly ILog m_log =
            LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private SQLiteConnection m_connection;
        private string m_connectionString;

        private FieldInfo[] m_Fields;
        private Dictionary<string, FieldInfo> m_FieldMap = [];

        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }

        public SQLiteEstateStore()
        {
        }

        public SQLiteEstateStore(string connectionString)
        {
            Initialise(connectionString);
        }

        public void Initialise(string connectionString)
        {
            DllmapConfigHelper.RegisterAssembly(typeof(SQLiteConnection).Assembly);

            m_connectionString = connectionString;

            m_log.Info("[ESTATE DB]: Sqlite - connecting: "+m_connectionString);

            m_connection = new SQLiteConnection(m_connectionString);
            m_connection.Open();

            Migration m = new(m_connection, Assembly, "EstateStore");
            m.Update();

            //m_connection.Close();
           // m_connection.Open();

            Type t = typeof(EstateSettings);
            m_Fields = t.GetFields(BindingFlags.NonPublic |
                                   BindingFlags.Instance |
                                   BindingFlags.DeclaredOnly);

            foreach (FieldInfo f in m_Fields)
                if (f.Name.Substring(0, 2) == "m_")
                    m_FieldMap[f.Name.Substring(2)] = f;
        }

        private string[] FieldList
        {
            get { return new List<string>(m_FieldMap.Keys).ToArray(); }
        }

        public EstateSettings LoadEstateSettings(UUID regionID, bool create)
        {
            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "SELECT `estate_settings`.`" + string.Join("`, `estate_settings`.`", FieldList) + "` FROM `estate_map` " +
                                  "LEFT JOIN `estate_settings` ON `estate_map`.`EstateID` = `estate_settings`.`EstateID` " +
                                  "WHERE `estate_settings`.`EstateID` IS NOT NULL AND `RegionID` = :RegionID";

                cmd.Parameters.AddWithValue(":RegionID", regionID.ToString());

                return DoLoad(cmd, regionID, create);
            }
        }

        private EstateSettings DoLoad(SQLiteCommand cmd, UUID regionID, bool create)
        {
            EstateSettings es = new();
            es.OnSave += StoreEstateSettings;
            SQLiteDataReader r = null;
            try
            {
                 r = cmd.ExecuteReader();
            }
            catch (SQLiteException)
            {
                m_log.Error("[SQLITE]: There was an issue loading the estate settings. " + 
                    " This can happen the first time running OpenSimulator with CSharpSqlite the first time. " + 
                    " OpenSimulator will probably crash, restart it and it should be good to go.");
            }

            if (r != null && r.Read())
            {
                foreach (string name in FieldList)
                {
                    if (m_FieldMap[name].GetValue(es) is bool)
                    {
                        int v = Convert.ToInt32(r[name]);
                        if (v != 0)
                            m_FieldMap[name].SetValue(es, true);
                        else
                            m_FieldMap[name].SetValue(es, false);
                    }
                    else if (m_FieldMap[name].GetValue(es) is UUID)
                    {
                        UUID uuid = UUID.Zero;

                        UUID.TryParse(r[name].ToString(), out uuid);
                        m_FieldMap[name].SetValue(es, uuid);
                    }
                    else
                    {
                        m_FieldMap[name].SetValue(es, Convert.ChangeType(r[name], m_FieldMap[name].FieldType));
                    }
                }
                r.Close();
            }
            else if (create)
            {
                DoCreate(es);
                LinkRegion(regionID, (int)es.EstateID);
            }

            LoadBanList(es);

            es.EstateManagers = LoadUUIDList(es.EstateID, "estate_managers");
            es.EstateAccess = LoadUUIDList(es.EstateID, "estate_users");
            es.EstateGroups = LoadUUIDList(es.EstateID, "estate_groups");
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

            using (SQLiteCommand cmd = m_connection.CreateCommand())
            {
                if (es.EstateID < 100)
                {
                    cmd.CommandText = "SELECT MAX(EstateID) FROM `estate_settings`";
                    cmd.Parameters.Clear();
                    uint a = 0;
                    object r = cmd.ExecuteScalar();
                    if(r!=null && !(r is DBNull))
                    {
                        a = Convert.ToUInt32(r);
                    }
                    if (a < 100)
                        a = 100;
                    ++a;
                    es.EstateID = a;
                }

                cmd.CommandText = "INSERT INTO `estate_settings` (`" + string.Join("`, `", names.ToArray()) + "`) VALUES ( :" + 
                                   string.Join(", :", names.ToArray()) + ")";

                cmd.Parameters.Clear();

                foreach (string name in FieldList)
                {
                    if (m_FieldMap[name].GetValue(es) is bool)
                    {
                        if ((bool)m_FieldMap[name].GetValue(es))
                            cmd.Parameters.AddWithValue(":" + name, "1");
                        else
                            cmd.Parameters.AddWithValue(":" + name, "0");
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue(":" + name, m_FieldMap[name].GetValue(es).ToString());
                    }
                }

                cmd.ExecuteNonQuery();
            }
        }

        public void StoreEstateSettings(EstateSettings es)
        {
            List<string> fields = new(FieldList);
            fields.Remove("EstateID");

            List<string> terms = [];

            foreach (string f in fields)
                terms.Add(f + "` = :" + f);

            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "UPDATE `estate_settings` SET `" + string.Join(", `", terms.ToArray()) + " WHERE `EstateID` = :EstateID";
                cmd.Parameters.AddWithValue(":EstateID", es.EstateID);

                foreach (string name in FieldList)
                {
                    if (m_FieldMap[name].GetValue(es) is bool)
                    {
                        if ((bool)m_FieldMap[name].GetValue(es))
                            cmd.Parameters.AddWithValue(":"+name, "1");
                        else
                            cmd.Parameters.AddWithValue(":"+name, "0");
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue(":"+name, m_FieldMap[name].GetValue(es).ToString());
                    }
                }

                cmd.ExecuteNonQuery();
            }

            SaveBanList(es);
            SaveUUIDList(es.EstateID, "estate_managers", es.EstateManagers);
            SaveUUIDList(es.EstateID, "estate_users", es.EstateAccess);
            SaveUUIDList(es.EstateID, "estate_groups", es.EstateGroups);
        }

        private void LoadBanList(EstateSettings es)
        {
            es.ClearBans();

            SQLiteDataReader r;

            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM `estateban` WHERE `EstateID` = :EstateID";
                cmd.Parameters.AddWithValue(":EstateID", es.EstateID);

                r = cmd.ExecuteReader();
            }

            while (r.Read())
            {
                EstateBan eb = new()
                {
                    EstateID = es.EstateID,
                    BannedUserID = DBGuid.FromDB(r["bannedUUID"]),
                    BannedHostAddress = "0.0.0.0",
                    BannedHostIPMask = "0.0.0.0",
                    BanningUserID = DBGuid.FromDB(r["banningUUID"]),
                    BanTime = Convert.ToInt32(r["banTime"])
                };
                es.AddBan(eb);
            }
            r.Close();
        }

        private void SaveBanList(EstateSettings es)
        {
            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM `estateban` WHERE `EstateID` = :EstateID";
                cmd.Parameters.AddWithValue(":EstateID", es.EstateID.ToString());

                cmd.ExecuteNonQuery();

                cmd.Parameters.Clear();

                cmd.CommandText = "INSERT INTO `estateban` (`EstateID`, `bannedUUID`, `bannedIp`, `bannedIpHostMask`, `bannedNameMask`, " +
                                  "`banningUUID`, `banTime`) " +
                                  "VALUES ( :EstateID, :bannedUUID, '', '', '', :banningUUID, :banTime )";

                foreach (EstateBan b in es.EstateBans)
                {
                    cmd.Parameters.AddWithValue(":EstateID", es.EstateID.ToString());
                    cmd.Parameters.AddWithValue(":bannedUUID", b.BannedUserID.ToString());
                    cmd.Parameters.AddWithValue(":banningUUID", b.BanningUserID.ToString());
                    cmd.Parameters.AddWithValue(":banTime", b.BanTime);

                    cmd.ExecuteNonQuery();
                    cmd.Parameters.Clear();
                }
            }
        }

        void SaveUUIDList(uint EstateID, string table, UUID[] data)
        {
            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM " + table + " WHERE `EstateID` = :EstateID";
                cmd.Parameters.AddWithValue(":EstateID", EstateID.ToString());

                cmd.ExecuteNonQuery();

                cmd.Parameters.Clear();

                cmd.CommandText = "INSERT INTO " + table + " (`EstateID`, `uuid`) VALUES ( :EstateID, :uuid )";

                foreach (UUID uuid in data)
                {
                    cmd.Parameters.AddWithValue(":EstateID", EstateID.ToString());
                    cmd.Parameters.AddWithValue(":uuid", uuid.ToString());

                    cmd.ExecuteNonQuery();
                    cmd.Parameters.Clear();
                }
            }
        }

        UUID[] LoadUUIDList(uint EstateID, string table)
        {
            List<UUID> uuids = [];
            SQLiteDataReader r;

            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "SELECT `uuid` FROM " + table + " WHERE `EstateID` = :EstateID";
                cmd.Parameters.AddWithValue(":EstateID", EstateID);

                r = cmd.ExecuteReader();
            }

            while (r.Read())
            {
                // EstateBan eb = new EstateBan();

                UUID.TryParse(r["uuid"].ToString(), out UUID uuid);

                uuids.Add(uuid);
            }
            r.Close();

            return uuids.ToArray();
        }

        public EstateSettings LoadEstateSettings(int estateID)
        {
            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "SELECT `" + string.Join("`, `", FieldList) + "` FROM `estate_settings` WHERE `EstateID` = :EstateID";
                cmd.Parameters.AddWithValue(":EstateID", estateID.ToString());

                return DoLoad(cmd, UUID.Zero, false);
            }
        }

        public List<EstateSettings> LoadEstateSettingsAll()
        {
            List<EstateSettings> estateSettings = new List<EstateSettings>();

            List<int> estateIds = GetEstatesAll();
            foreach (int estateId in estateIds)
                estateSettings.Add(LoadEstateSettings(estateId));

            return estateSettings;
        }

        public List<int> GetEstates(string search)
        {
            List<int> result = [];

            string sql = "SELECT `EstateID` FROM `estate_settings` WHERE `EstateName` = :EstateName";
            SQLiteDataReader r;

            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue(":EstateName", search);

                r = cmd.ExecuteReader();
            }

            while (r.Read())
            {
                result.Add(Convert.ToInt32(r["EstateID"]));
            }
            r.Close();

            return result;
        }

        public List<int> GetEstatesAll()
        {
            List<int> result = [];

            SQLiteDataReader r;

            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "SELECT `EstateID` FROM `estate_settings`";

                r = cmd.ExecuteReader();
            }

            while (r.Read())
            {
                result.Add(Convert.ToInt32(r["EstateID"]));
            }
            r.Close();

            return result;
        }

        public List<int> GetEstatesByOwner(UUID ownerID)
        {
            List<int> result = [];

            SQLiteDataReader r;

            using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
            {
                cmd.CommandText = "SELECT `EstateID` FROM `estate_settings` WHERE `EstateOwner` = :EstateOwner";
                cmd.Parameters.AddWithValue(":EstateOwner", ownerID.ToString());

                r = cmd.ExecuteReader();
            }

            while (r.Read())
            {
                result.Add(Convert.ToInt32(r["EstateID"]));
            }
            r.Close();

            return result;
        }

        public bool LinkRegion(UUID regionID, int estateID)
        {
            using(SQLiteTransaction transaction = m_connection.BeginTransaction())
            {
                // Delete any existing estate mapping for this region.
                using(SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM `estate_map` WHERE `RegionID` = :RegionID";
                    cmd.Transaction = transaction;
                    cmd.Parameters.AddWithValue(":RegionID", regionID.ToString());

                    cmd.ExecuteNonQuery();
                }

                using(SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
                {
                    cmd.CommandText = "INSERT INTO `estate_map` (`RegionID`, `EstateID`) VALUES (:RegionID, :EstateID)";
                    cmd.Transaction = transaction;
                    cmd.Parameters.AddWithValue(":RegionID", regionID.ToString());
                    cmd.Parameters.AddWithValue(":EstateID", estateID.ToString());

                    if (cmd.ExecuteNonQuery() == 0)
                    {
                        transaction.Rollback();
                        return false;
                    }
                    else
                    {
                        transaction.Commit();
                        return true;
                    }
                }
            }
        }

        public List<UUID> GetRegions(int estateID)
        {
            List<UUID> result = [];

            try
            {
                using (SQLiteCommand cmd = (SQLiteCommand)m_connection.CreateCommand())
                {
                    cmd.CommandText = "SELECT `RegionID` FROM `estate_map` WHERE `EstateID` = :EstateID";
                    cmd.Parameters.AddWithValue(":EstateID", estateID.ToString());

                    using (SQLiteDataReader r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                            result.Add(DBGuid.FromDB(r["RegionID"]));
                        r.Close();
                    }
                }
            }
            catch (Exception e)
            {
                m_log.Error("[REGION DB]: Error reading estate map. " + e.ToString());
                return result;
            }

            return result;
        }

        public bool DeleteEstate(int estateID)
        {
            return false;
        }
    }
}
