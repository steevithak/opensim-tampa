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
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using MySql.Data.MySqlClient;
using OpenMetaverse;
using OpenSim.Framework;
using OpenSim.Data;
using RegionFlags = OpenSim.Framework.RegionFlags;

namespace OpenSim.Data.MySQL
{
    public class MySqlRegionData : MySqlFramework, IRegionData
    {
        private string m_Realm;
        private List<string> m_ColumnNames;
        //private string m_connectionString;

        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }

        public MySqlRegionData(string connectionString, string realm)
                : base(connectionString)
        {
            m_Realm = realm;
            m_connectionString = connectionString;

            using MySqlConnection dbcon = new(m_connectionString);

            dbcon.Open();
            Migration m = new(dbcon, Assembly, "GridStore");
            m.Update();
            dbcon.Close();
        }

        public List<RegionData> Get(string regionName, UUID scopeID)
        {
            string command = $"SELECT * FROM `{m_Realm}` WHERE `regionName` LIKE ?regionName";
            if (scopeID.IsNotZero())
                command += " AND `ScopeID` = ?scopeID";

            command += " ORDER BY `regionName`";

            using MySqlCommand cmd = new(command);

            cmd.Parameters.AddWithValue("?regionName", regionName);
            if (scopeID.IsNotZero())
                cmd.Parameters.AddWithValue("?scopeID", scopeID.ToString());

            return RunCommand(cmd);
        }

        public RegionData GetSpecific(string regionName, UUID scopeID)
        {
            string command = $"SELECT * FROM `{m_Realm}` WHERE `regionName` = ?regionName";
            if (scopeID.IsNotZero())
                command += " AND `ScopeID` = ?scopeID";

            using MySqlCommand cmd = new(command);

            cmd.Parameters.AddWithValue("?regionName", regionName);
            if (scopeID.IsNotZero())
                cmd.Parameters.AddWithValue("?scopeID", scopeID.ToString());

            List<RegionData> ret = RunCommand(cmd);
            if (ret.Count == 0)
                return null;

            return ret[0];

        }

        public RegionData Get(int posX, int posY, UUID scopeID)
        {
            string command = $"SELECT * FROM `{m_Realm}` WHERE `locX` BETWEEN ?startX AND ?endX AND `locY` BETWEEN ?startY AND ?endY";
            if (scopeID.IsNotZero())
                command += " AND `ScopeID` = ?scopeID";

            int startX = posX - (int)Constants.MaximumRegionSize;
            int startY = posY - (int)Constants.MaximumRegionSize;
            int endX = posX;
            int endY = posY;

            List<RegionData> ret;
            using (MySqlCommand cmd = new(command))
            {
                cmd.Parameters.AddWithValue("?startX", startX.ToString());
                cmd.Parameters.AddWithValue("?startY", startY.ToString());
                cmd.Parameters.AddWithValue("?endX", endX.ToString());
                cmd.Parameters.AddWithValue("?endY", endY.ToString());
                if (scopeID.IsNotZero())
                    cmd.Parameters.AddWithValue("?scopeID", scopeID.ToString());

                ret = RunCommand(cmd);
            }

            if (ret.Count == 0)
                return null;

            // find the first that contains pos
            RegionData rg = null;
            foreach (RegionData r in ret)
            {
                if (posX >= r.posX && posX < r.posX + r.sizeX
                    && posY >= r.posY && posY < r.posY + r.sizeY)
                {
                    rg = r;
                    break;
                }
            }

            return rg;
        }

        public RegionData Get(UUID regionID, UUID scopeID)
        {
            string command = $"SELECT * FROM `{m_Realm}` WHERE `uuid` = ?regionID";
            if (!scopeID.IsZero())
                command += " AND `ScopeID` = ?scopeID";

            using MySqlCommand cmd = new(command);

            cmd.Parameters.AddWithValue("?regionID", regionID.ToString());
            cmd.Parameters.AddWithValue("?scopeID", scopeID.ToString());

            List<RegionData> ret = RunCommand(cmd);
            if (ret.Count == 0)
                return null;

            return ret[0];
        }

        public List<RegionData> Get(int startX, int startY, int endX, int endY, UUID scopeID)
        {
/* fix size regions
            string command = "select * from `"+m_Realm+"` where locX between ?startX and ?endX and locY between ?startY and ?endY";
            if (scopeID != UUID.Zero)
                command += " and ScopeID = ?scopeID";

            using (MySqlCommand cmd = new MySqlCommand(command))
            {
                cmd.Parameters.AddWithValue("?startX", startX.ToString());
                cmd.Parameters.AddWithValue("?startY", startY.ToString());
                cmd.Parameters.AddWithValue("?endX", endX.ToString());
                cmd.Parameters.AddWithValue("?endY", endY.ToString());
                cmd.Parameters.AddWithValue("?scopeID", scopeID.ToString());

                return RunCommand(cmd);
            }
 */
            string command = $"SELECT * FROM `{m_Realm}` WHERE `locX` BETWEEN ?startX AND ?endX AND `locY` BETWEEN ?startY AND ?endY";
            if (scopeID != UUID.Zero)
                command += " AND `ScopeID` = ?scopeID";

            int qstartX = startX - (int)Constants.MaximumRegionSize;
            int qstartY = startY - (int)Constants.MaximumRegionSize;

            List<RegionData> dbret;
            using (MySqlCommand cmd = new(command))
            {
                cmd.Parameters.AddWithValue("?startX", qstartX.ToString());
                cmd.Parameters.AddWithValue("?startY", qstartY.ToString());
                cmd.Parameters.AddWithValue("?endX", endX.ToString());
                cmd.Parameters.AddWithValue("?endY", endY.ToString());
                cmd.Parameters.AddWithValue("?scopeID", scopeID.ToString());

                dbret = RunCommand(cmd);
            }

            List<RegionData> ret = [];

            if (dbret.Count == 0)
                return ret;

            foreach (RegionData r in dbret)
            {
                if (r.posX + r.sizeX > startX && r.posX <= endX
                    && r.posY + r.sizeY > startY && r.posY <= endY)
                    ret.Add(r);
            }
            return ret;
        }

        public List<RegionData> RunCommand(MySqlCommand cmd)
        {
            List<RegionData> retList = [];

            using (MySqlConnection dbcon = new(m_connectionString))
            {
                dbcon.Open();
                cmd.Connection = dbcon;

                using (MySqlDataReader result = cmd.ExecuteReader())
                {
                    while (result.Read())
                    {
                        RegionData ret = new()
                        {
                            Data = [],

                            RegionID = DBGuid.FromDB(result["uuid"]),
                            ScopeID = DBGuid.FromDB(result["ScopeID"]),

                            RegionName = result["regionName"].ToString(),
                            posX = Convert.ToInt32(result["locX"]),
                            posY = Convert.ToInt32(result["locY"]),
                            sizeX = Convert.ToInt32(result["sizeX"]),
                            sizeY = Convert.ToInt32(result["sizeY"])
                        };

                        CheckColumnNames(result);

                        foreach (string s in m_ColumnNames)
                        {
                            if (s == "uuid")
                                continue;
                            if (s == "ScopeID")
                                continue;
                            if (s == "regionName")
                                continue;
                            if (s == "locX")
                                continue;
                            if (s == "locY")
                                continue;

                            object value = result[s];
                            if (value is DBNull)
                                ret.Data[s] = null;
                            else
                                ret.Data[s] = result[s].ToString();
                        }

                        retList.Add(ret);
                    }
                }
                cmd.Connection = null;
                dbcon.Close();
            }

            return retList;
        }

        private void CheckColumnNames(MySqlDataReader result)
        {
            if (m_ColumnNames != null)
                return;

            List<string> columnNames = [];

            DataTable schemaTable = result.GetSchemaTable();
            foreach (DataRow row in schemaTable.Rows)
            {
                if (row["ColumnName"] != null)
                    columnNames.Add(row["ColumnName"].ToString());
            }

            m_ColumnNames = columnNames;
        }

        public bool Store(RegionData data)
        {
            data.Data.Remove("uuid");
            data.Data.Remove("ScopeID");
            data.Data.Remove("regionName");
            data.Data.Remove("posX");
            data.Data.Remove("posY");
            data.Data.Remove("sizeX");
            data.Data.Remove("sizeY");
            data.Data.Remove("locX");
            data.Data.Remove("locY");

            if (data.RegionName.Length > 128)
                data.RegionName = data.RegionName.Substring(0, 128);

            string[] fields = new List<string>(data.Data.Keys).ToArray();

            using MySqlCommand cmd = new();

            string update = $"UPDATE `{m_Realm}` SET `locX` = ?posX, `locY` = ?posY, `sizeX` = ?sizeX, `sizeY` = ?sizeY";
            foreach (string field in fields)
            {
                update += ", ";
                update += "`" + field + "` = ?" + field;

                cmd.Parameters.AddWithValue("?" + field, data.Data[field]);
            }

            update += " WHERE `uuid` = ?regionID";

            if (!data.ScopeID.IsZero())
                update += " AND `ScopeID` = ?scopeID";

            cmd.CommandText = update;
            cmd.Parameters.AddWithValue("?regionID", data.RegionID.ToString());
            cmd.Parameters.AddWithValue("?regionName", data.RegionName);
            cmd.Parameters.AddWithValue("?scopeID", data.ScopeID.ToString());
            cmd.Parameters.AddWithValue("?posX", data.posX.ToString());
            cmd.Parameters.AddWithValue("?posY", data.posY.ToString());
            cmd.Parameters.AddWithValue("?sizeX", data.sizeX.ToString());
            cmd.Parameters.AddWithValue("?sizeY", data.sizeY.ToString());

            if (ExecuteNonQuery(cmd) < 1)
            {
                string insert = $"INSERT INTO `{m_Realm}` (`uuid`, `ScopeID`, `locX`, `locY`, `sizeX`, `sizeY`, `regionName`, `" +
                                string.Join("`, `", fields) +
                                "`) VALUES ( ?regionID, ?scopeID, ?posX, ?posY, ?sizeX, ?sizeY, ?regionName, ?" + string.Join(", ?", fields) + ")";

                cmd.CommandText = insert;

                if (ExecuteNonQuery(cmd) < 1)
                {
                    return false;
                }
            }

            return true;
        }

        public bool SetDataItem(UUID regionID, string item, string value)
        {
            using MySqlCommand cmd = new($"UPDATE `{m_Realm}` SET `" + item + "` = ?" + item + " WHERE `uuid` = ?UUID");

            cmd.Parameters.AddWithValue("?" + item, value);
            cmd.Parameters.AddWithValue("?UUID", regionID.ToString());

            if (ExecuteNonQuery(cmd) > 0)
                return true;

            return false;
        }

        public bool Delete(UUID regionID)
        {
            using MySqlCommand cmd = new($"DELETE FROM `{m_Realm}` WHERE `uuid` = ?UUID");

            cmd.Parameters.AddWithValue("?UUID", regionID.ToString());

            if (ExecuteNonQuery(cmd) > 0)
                return true;

            return false;
        }

        public List<RegionData> GetDefaultRegions(UUID scopeID)
        {
            return Get((int)RegionFlags.DefaultRegion, scopeID);
        }

        public List<RegionData> GetDefaultHypergridRegions(UUID scopeID)
        {
            return Get((int)RegionFlags.DefaultHGRegion, scopeID);
        }

        public List<RegionData> GetFallbackRegions(UUID scopeID)
        {
            return Get((int)RegionFlags.FallbackRegion, scopeID);
        }

        public List<RegionData> GetHyperlinks(UUID scopeID)
        {
            return Get((int)RegionFlags.Hyperlink, scopeID);
        }

        public List<RegionData> GetOnlineRegions(UUID scopeID)
        {
            return Get((int)RegionFlags.RegionOnline, scopeID);
        }

        private List<RegionData> Get(int regionFlags, UUID scopeID)
        {
            string command = $"SELECT * FROM `{m_Realm}` WHERE (`flags` & " + regionFlags.ToString() + ") <> 0";
            if (!scopeID.IsZero())
                command += " AND `ScopeID` = ?scopeID";

            using MySqlCommand cmd = new(command);

            cmd.Parameters.AddWithValue("?scopeID", scopeID.ToString());

            return RunCommand(cmd);
        }
    }
}