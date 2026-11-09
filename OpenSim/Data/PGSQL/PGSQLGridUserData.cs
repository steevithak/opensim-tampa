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
using OpenMetaverse;
using OpenSim.Framework;
using System;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;

namespace OpenSim.Data.PGSQL
{
    /// <summary>
    /// A PGSQL Interface for Avatar Storage
    /// </summary>
    public class PGSQLGridUserData : PGSQLGenericTableHandler<GridUserData>,
            IGridUserData
    {
//        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public PGSQLGridUserData(string connectionString, string realm) :
            base(connectionString, realm, "GridUserStore")
        {
        }

        public new GridUserData Get(string userID)
        {
            GridUserData[] ret = Get("UserID", userID);

            if (ret.Length == 0)
                return null;

            return ret[0];
        }

        public GridUserData[] GetAll(string userID)
        {
            if (!UUID.TryParse(userID, out UUID uuid))
                return [];

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new($"SELECT * FROM {m_Realm} WHERE \"UserID\" LIKE :uuid", conn);

            cmd.Parameters.AddWithValue("uuid", uuid.ToString() + "%");
            conn.Open();

            return DoQuery(cmd);
        }

        public GridUserData[] GetOnline()
        {
            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new($"SELECT * FROM {m_Realm} WHERE \"Online\" = 'True'", conn);

            conn.Open();

            return DoQuery(cmd);
        }

        public int GetActiveUserCount()
        {
            return (int)GetCount("\"Login\"::INT > (EXTRACT(EPOCH FROM CURRENT_TIMESTAMP) - (30*86400))");
        }
    }
}
