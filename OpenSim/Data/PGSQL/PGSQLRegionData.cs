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
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ''AS IS'' AND ANY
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
using OpenMetaverse;
using OpenSim.Data;
using OpenSim.Framework;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Reflection;
using RegionFlags = OpenSim.Framework.RegionFlags;

namespace OpenSim.Data.PGSQL
{
    /// <summary>
    /// A PGSQL Interface for the Region Server.
    /// </summary>
    public class PGSQLRegionData : IRegionData
    {
        private string m_Realm;
        private List<string> m_ColumnNames = null;
        private string m_ConnectionString;
        private PGSQLManager m_database;
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected Dictionary<string, string> m_FieldTypes = [];

        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }

        public PGSQLRegionData(string connectionString, string realm)
        {
            m_Realm = realm;
            m_ConnectionString = connectionString;
            m_database = new PGSQLManager(connectionString);

            using (NpgsqlConnection conn = new(m_ConnectionString))
            {
                conn.Open();
                Migration m = new(conn, GetType().Assembly, "GridStore");
                m.Update();
            }
            LoadFieldTypes();
         }

        private void LoadFieldTypes()
        {
            m_FieldTypes = [];

            string query = "SELECT \"column_name\", \"data_type\" " +
                           "FROM INFORMATION_SCHEMA.COLUMNS " +
                           $"WHERE \"table_name\" = LOWER('{m_Realm}');";

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                conn.Open();
                using (NpgsqlDataReader rdr = cmd.ExecuteReader())
                {
                    while (rdr.Read())
                    {
                        // query produces 0 to many rows of single column, so always add the first item in each row
                        m_FieldTypes[(string)rdr[0]] = (string)rdr[1];
                    }
                }
            }
        }

        public List<RegionData> Get(string regionName, UUID scopeID)
        {
            string query = "SELECT * FROM \"regions\" WHERE lower(\"regionName\") LIKE lower(:regionName) ";

            if (!scopeID.IsZero())
                query += " AND \"ScopeID\" = :scopeID";
            query += " ORDER BY lower(\"regionName\")";

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(m_database.CreateParameter("regionName", regionName));
                if (!scopeID.IsZero())
                    cmd.Parameters.Add(m_database.CreateParameter("scopeID", scopeID));
                conn.Open();
                return RunCommand(cmd);
            }
        }

        public RegionData GetSpecific(string regionName, UUID scopeID)
        {
            string query = "SELECT * FROM \"regions\" WHERE lower(\"regionName\") = lower(:regionName) ";

            if (!scopeID.IsZero())
                query += " AND \"ScopeID\" = :scopeID";

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(m_database.CreateParameter("regionName", regionName));
                if (!scopeID.IsZero())
                    cmd.Parameters.Add(m_database.CreateParameter("scopeID", scopeID));
                conn.Open();
                List<RegionData> ret = RunCommand(cmd);
                if (ret.Count == 0)
                    return null;

                return ret[0];
            }
        }

        public RegionData Get(int posX, int posY, UUID scopeID)
        {
            // extend database search for maximum region size area
            string query = "SELECT * FROM \"regions\" WHERE \"locX\" BETWEEN :startX AND :endX AND \"locY\" BETWEEN :startY AND :endY";

            if (!scopeID.IsZero())
                query += " AND \"ScopeID\" = :scopeID";

            int startX = posX - (int)Constants.MaximumRegionSize;
            int startY = posY - (int)Constants.MaximumRegionSize;
            int endX = posX;
            int endY = posY;

            List<RegionData> ret;
            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(m_database.CreateParameter("startX", startX));
                cmd.Parameters.Add(m_database.CreateParameter("startY", startY));
                cmd.Parameters.Add(m_database.CreateParameter("endX", endX));
                cmd.Parameters.Add(m_database.CreateParameter("endY", endY));
                if (!scopeID.IsZero())
                    cmd.Parameters.Add(m_database.CreateParameter("scopeID", scopeID));
                conn.Open();
                ret = RunCommand(cmd);
            }

            if (ret.Count == 0)
                return null;

            // Find the first that contains pos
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
            string query = "SELECT * FROM \"regions\" WHERE \"uuid\" = :regionID";

            if (!scopeID.IsZero())
                query += " AND \"ScopeID\" = :scopeID";

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(m_database.CreateParameter("regionID", regionID));
                if (!scopeID.IsZero())
                    cmd.Parameters.Add(m_database.CreateParameter("scopeID", scopeID));
                conn.Open();
                List<RegionData> ret = RunCommand(cmd);
                if (ret.Count == 0)
                    return null;

                return ret[0];
            }
        }

        public List<RegionData> Get(int startX, int startY, int endX, int endY, UUID scopeID)
        {
            // extend database search for maximum region size area
            string query = "SELECT * FROM \"regions\" WHERE \"locX\" BETWEEN :startX AND :endX AND \"locY\" BETWEEN :startY AND :endY";

            if (!scopeID.IsZero())
                query += " AND \"ScopeID\" = :scopeID";

            int qstartX = startX - (int)Constants.MaximumRegionSize;
            int qstartY = startY - (int)Constants.MaximumRegionSize;

            List<RegionData> dbret;

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(m_database.CreateParameter("startX", qstartX));
                cmd.Parameters.Add(m_database.CreateParameter("startY", qstartY));
                cmd.Parameters.Add(m_database.CreateParameter("endX", endX));
                cmd.Parameters.Add(m_database.CreateParameter("endY", endY));
                if (!scopeID.IsZero())
                    cmd.Parameters.Add(m_database.CreateParameter("scopeID", scopeID));
                conn.Open();

                dbret = RunCommand(cmd);
            }

            List<RegionData> ret = [];

            if(dbret.Count == 0)
                return ret;

            foreach (RegionData r in dbret)
            {
                if (r.posX + r.sizeX > startX && r.posX <= endX
                    && r.posY + r.sizeY > startY && r.posY <= endY)
                    ret.Add(r);
            }
            return ret;
        }

        public List<RegionData> RunCommand(NpgsqlCommand cmd)
        {
            List<RegionData> retList = [];

            using NpgsqlDataReader result = cmd.ExecuteReader();

            while (result.Read())
            {
                RegionData ret = new()
                {
                    Data = []
                };

                UUID.TryParse(result["uuid"].ToString(), out UUID regionID);
                ret.RegionID = regionID;
                UUID.TryParse(result["ScopeID"].ToString(), out UUID scope);
                ret.ScopeID = scope;
                ret.RegionName = result["regionName"].ToString();
                ret.posX = Convert.ToInt32(result["locX"]);
                ret.posY = Convert.ToInt32(result["locY"]);
                ret.sizeX = Convert.ToInt32(result["sizeX"]);
                ret.sizeY = Convert.ToInt32(result["sizeY"]);

                if (m_ColumnNames == null)
                {
                    m_ColumnNames = [];

                    DataTable schemaTable = result.GetSchemaTable();
                    foreach (DataRow row in schemaTable.Rows)
                        m_ColumnNames.Add(row["ColumnName"].ToString());
                }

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

                    ret.Data[s] = result[s].ToString();
                }

                retList.Add(ret);
            }
            return retList;
        }

        public bool Store(RegionData data)
        {
            string[] baseFields = ["uuid", "ScopeID", "regionName", "posX", "posY", "sizeX", "sizeY", "locX", "locY"];
        
            List<string> fields = data.Data.Keys.Where(k => !baseFields.Contains(k) && m_FieldTypes.ContainsKey(k)).ToList();
        
            List<string> columns = ["uuid", "ScopeID", "locX", "locY", "sizeX", "sizeY", "regionName", .. fields];
            List<string> values = ["regionID", "scopeID", "posX", "posY", "sizeX", "sizeY", "regionName", .. fields];
        
            string query = $"INSERT INTO \"regions\" ({string.Join(", ", columns.Select(c => $"\"{c}\""))}) " +
                           $"VALUES ({string.Join(", ", values.Select(p => ":" + p))}) " +
                           $"ON CONFLICT (\"uuid\") DO UPDATE SET " +
                           string.Join(", ", Enumerable.Range(2, columns.Count - 2).Select(i => $"\"{columns[i]}\" = :{values[i]}"));
        
            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);
        
            cmd.Parameters.Add(m_database.CreateParameter("regionID", data.RegionID));
            cmd.Parameters.Add(m_database.CreateParameter("scopeID", data.ScopeID));
            cmd.Parameters.Add(m_database.CreateParameter("posX", data.posX));
            cmd.Parameters.Add(m_database.CreateParameter("posY", data.posY));
            cmd.Parameters.Add(m_database.CreateParameter("sizeX", data.sizeX));
            cmd.Parameters.Add(m_database.CreateParameter("sizeY", data.sizeY));
            cmd.Parameters.Add(m_database.CreateParameter("regionName", data.RegionName));
        
            foreach (string f in fields)
                cmd.Parameters.Add(m_database.CreateParameter(f, data.Data[f], m_FieldTypes[f]));
        
            try
            {
                conn.Open();
                return cmd.ExecuteNonQuery() > 0;
            }
            catch (Exception ex)
            {
                m_log.WarnFormat("[PGSQL Grid]: Error storing region {0}: {1} SQL: {2}", data.RegionID, ex.Message, query);
                return false;
            }
        }

        public bool SetDataItem(UUID regionID, string item, string value)
        {
            if (!m_FieldTypes.TryGetValue(item, out string type))
                return false;

            string query = $"UPDATE \"regions\" SET \"{item}\" = :itemvalue WHERE \"uuid\" = :UUID";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("itemvalue", value, type));
            cmd.Parameters.Add(m_database.CreateParameter("UUID", regionID));
            conn.Open();
            if (cmd.ExecuteNonQuery() > 0)
                return true;
            return false;
        }

        public bool Delete(UUID regionID)
        {
            string query = "DELETE FROM \"regions\" WHERE \"uuid\" = :UUID";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("UUID", regionID));
            conn.Open();
            if (cmd.ExecuteNonQuery() > 0)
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
            string query = "SELECT * FROM \"regions\" WHERE (\"flags\" & :regionflags) <> 0";
            if (!scopeID.IsZero())
                query += " AND \"ScopeID\" = :scopeID";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("regionflags", regionFlags));
            cmd.Parameters.Add(m_database.CreateParameter("scopeID", scopeID));
            conn.Open();
            return RunCommand(cmd);
        }
    }
}
