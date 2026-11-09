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

using OpenMetaverse;
using OpenSim.Framework;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Text;

namespace OpenSim.Data.SQLite
{
    public class SQLiteUserAccountData : SQLiteGenericTableHandler<UserAccountData>, IUserAccountData
    {
        public SQLiteUserAccountData(string connectionString, string realm)
                : base(connectionString, realm, "UserAccount")
        {
        }

        public UserAccountData[] GetUsers(UUID scopeID, string query)
        {
            string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            List<string> names = [];

            foreach (string word in words)
            {
                if (word.Length < 3 || word.Length > 128)
                    continue;
                names.Add(word);
                if (names.Count == 2)
                    break;
            }

            if (names.Count == 0)
                return [];

            using (SQLiteCommand cmd = new())
            {
                cmd.CommandText = "SELECT * FROM " + m_Realm + " WHERE " +
                    " (`ScopeID` = :ScopeID OR `ScopeID` = '00000000-0000-0000-0000-000000000000') AND " +
                    " (`FirstName` LIKE :searchFirst " + ((names.Count == 1) ? "OR" : "AND") + " `LastName` LIKE :searchLast) AND `active` = 1";

                cmd.Parameters.AddWithValue(":ScopeID", scopeID.ToString());
                cmd.Parameters.AddWithValue(":searchFirst", "%" + names[0] + "%");
                cmd.Parameters.AddWithValue(":searchLast", "%" + ((names.Count == 1) ? names[0] : names[1]) + "%");

                return DoQuery(cmd);
            }
        }

        public UserAccountData[] GetUsersByIDs(List<string> ids)
        {
            using (SQLiteCommand cmd = new())
            {
                List<UUID> uuids = [];
                foreach (string id in ids)
                {
                    if (UUID.TryParse(id, out UUID uuid))
                        uuids.Add(uuid);
                }

                if (uuids.Count == 0)
                    return [];

                cmd.CommandText = $"SELECT * FROM {m_Realm} WHERE `PrincipalID` IN ({string.Join(",", uuids)})";

                return DoQuery(cmd);
            }
        }

        public UserAccountData[] GetGods()
        {
            using (SQLiteCommand cmd = new())
            {
                cmd.CommandText = "SELECT * FROM " + m_Realm + " WHERE `UserLevel` >= 200";
                return DoQuery(cmd);
            }
        }
    }
}
