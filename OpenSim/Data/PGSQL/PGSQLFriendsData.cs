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

using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using OpenMetaverse;
using OpenSim.Framework;
using System.Reflection;
using System.Text;
using Npgsql;

namespace OpenSim.Data.PGSQL
{
    public class PGSQLFriendsData : PGSQLGenericTableHandler<FriendsData>, IFriendsData
    {
        public PGSQLFriendsData(string connectionString, string realm)
            : base(connectionString, realm, "FriendsStore")
        {
            using (NpgsqlConnection conn = new(m_ConnectionString))
            {
                conn.Open();
                Migration m = new(conn, GetType().Assembly, "FriendsStore");
                m.Update();
            }
        }


        public override bool Delete(string principalID, string friend)
        {
            bool ret = UUID.TryParse(principalID, out UUID princUUID);

            if (ret)
                return Delete(princUUID, friend);
            else
                return false;
        }

        public bool Delete(UUID principalID, string friend)
        {
            string query = "DELETE FROM \"friends\" WHERE \"PrincipalID\" = :PrincipalID AND \"Friend\" = :Friend";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("PrincipalID", principalID.ToString()));
            cmd.Parameters.Add(m_database.CreateParameter("Friend", friend));

            conn.Open();
            cmd.ExecuteNonQuery();

            return true;
        }

        public FriendsData[] GetFriends(string principalID)
        {
            bool ret = UUID.TryParse(principalID, out UUID princUUID);

            if (ret)
                return GetFriends(princUUID);
            else
                return [];
        }

        public FriendsData[] GetFriends(UUID principalID)
        {
            string query = "SELECT a.*, CASE WHEN b.\"Flags\" IS NULL THEN '-1' ELSE b.\"Flags\" END AS \"TheirFlags\" FROM \"friends\" AS a " +
                           " LEFT JOIN \"friends\" AS b ON a.\"PrincipalID\" = b.\"Friend\" AND a.\"Friend\" = b.\"PrincipalID\" " +
                           " WHERE a.\"PrincipalID\" = :PrincipalID";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("PrincipalID", principalID.ToString()));

            conn.Open();
            return DoQuery(cmd);
        }
    }
}
