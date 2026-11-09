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

using Npgsql;
using NpgsqlTypes;
using OpenMetaverse;
using OpenSim.Framework;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSim.Data.PGSQL
{
    public class PGSQLAuthenticationData : IAuthenticationData
    {
        private string m_Realm;
        private int m_LastExpire = 0;
        private string m_ConnectionString;
        private PGSQLManager m_database;

        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }

        public PGSQLAuthenticationData(string connectionString, string realm)
        {
            m_Realm = realm;
            m_ConnectionString = connectionString;
            using (NpgsqlConnection conn = new(m_ConnectionString))
            {
                conn.Open();
                Migration m = new(conn, GetType().Assembly, "AuthStore");
                m_database = new PGSQLManager(m_ConnectionString);
                m.Update();
            }
        }

        public AuthenticationData Get(UUID principalID)
        {
            AuthenticationData ret = new() { Data = [] };

            string query = "SELECT \"passwordHash\", \"passwordSalt\", \"webLoginKey\", \"accountType\" FROM \"auth\" WHERE \"uuid\" = :principalID";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("principalID", principalID));
            conn.Open();

            using NpgsqlDataReader result = cmd.ExecuteReader();

            if (result.Read())
            {
                ret.PrincipalID = principalID;
                ret.Data["passwordHash"] = result["passwordHash"];
                ret.Data["passwordSalt"] = result["passwordSalt"];
                ret.Data["webLoginKey"] = result["webLoginKey"];
                ret.Data["accountType"] = result["accountType"];

                return ret;
            }
            return null;
        }

        public bool Store(AuthenticationData data)
        {
            data.Data.Remove("UUID");
            data.Data.Remove("uuid");

            /*
            Dictionary<string, object> oAuth = new Dictionary<string, object>();

            foreach (KeyValuePair<string, object> oDado in data.Data)
            {
                if (oDado.Key != oDado.Key.ToLower())
                {
                    oAuth.Add(oDado.Key.ToLower(), oDado.Value);
                }
            }
            foreach (KeyValuePair<string, object> oDado in data.Data)
            {
                if (!oAuth.ContainsKey(oDado.Key.ToLower())) {
                    oAuth.Add(oDado.Key.ToLower(), oDado.Value);
                }
            }
            */
            string[] fields = new List<string>(data.Data.Keys).ToArray();
            StringBuilder updateBuilder = new();

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new();

            updateBuilder.Append("UPDATE \"auth\" SET ");

            bool first = true;
            foreach (string field in fields)
            {
                if (!first)
                    updateBuilder.Append(", ");
                updateBuilder.AppendFormat("\"{0}\" = :{0}", field);

                first = false;

                cmd.Parameters.Add(m_database.CreateParameter("" + field, data.Data[field]));
            }

            updateBuilder.Append(" WHERE \"uuid\" = :principalID");

            cmd.CommandText = updateBuilder.ToString();
            cmd.Connection = conn;
            cmd.Parameters.Add(m_database.CreateParameter("principalID", data.PrincipalID));

            conn.Open();
            if (cmd.ExecuteNonQuery() < 1)
            {
                StringBuilder insertBuilder = new();

                insertBuilder.Append("INSERT INTO \"auth\" (\"uuid\", \"");
                insertBuilder.Append(string.Join("\", \"", fields));
                insertBuilder.Append("\") VALUES (:principalID, :");
                insertBuilder.Append(string.Join(", :", fields));
                insertBuilder.Append(")");

                cmd.CommandText = insertBuilder.ToString();

                if (cmd.ExecuteNonQuery() < 1)
                {
                    return false;
                }
            }
            return true;
        }

        public bool SetDataItem(UUID principalID, string item, string value)
        {
            if (!Regex.IsMatch(item, @"^\w+$") || !Regex.IsMatch(value, @"^\w+$"))
                return false;

            string query = $"UPDATE \"auth\" SET \"{item}\" = :item_value WHERE \"uuid\" = :UUID";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("item_value", value));
            cmd.Parameters.Add(m_database.CreateParameter("UUID", principalID));
            conn.Open();

            if (cmd.ExecuteNonQuery() > 0)
                return true;
            return false;
        }

        public bool SetToken(UUID principalID, string token, int lifetime)
        {
            if (System.Environment.TickCount - m_LastExpire > 30000)
                DoExpire();

            DateTime validDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified).AddMinutes(lifetime);
            string query = "INSERT INTO \"tokens\" (\"uuid\", \"token\", \"validity\") VALUES (:principalID, :token, :lifetime)";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("principalID", principalID));
            cmd.Parameters.Add(m_database.CreateParameter("token", token));
            cmd.Parameters.Add(m_database.CreateParameter("lifetime", validDate));
            conn.Open();

            if (cmd.ExecuteNonQuery() > 0)
            {
                return true;
            }
            return false;
        }

        public bool CheckToken(UUID principalID, string token, int lifetime)
        {
            if (System.Environment.TickCount - m_LastExpire > 30000)
                DoExpire();

            DateTime validDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified).AddMinutes(lifetime);
            string query = "UPDATE \"tokens\" SET \"validity\" = :validDate WHERE \"uuid\" = :principalID AND \"token\" = :token AND \"validity\" > (CURRENT_DATE + CURRENT_TIME)";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("principalID", principalID));
            cmd.Parameters.Add(m_database.CreateParameter("token", token));
            cmd.Parameters.Add(m_database.CreateParameter("validDate", validDate));
            conn.Open();

            if (cmd.ExecuteNonQuery() > 0)
            {
                return true;
            }
            return false;
        }

        private void DoExpire()
        {
            DateTime currentDateTime = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Unspecified);
            string query = "DELETE FROM \"tokens\" WHERE \"validity\" < :currentDateTime";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            conn.Open();
            cmd.Parameters.Add(m_database.CreateParameter("currentDateTime", currentDateTime));
            cmd.ExecuteNonQuery();
            
            m_LastExpire = System.Environment.TickCount;
        }
    }
}
