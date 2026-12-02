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
using OpenMetaverse;
using System;
using System.Collections.Generic;

namespace OpenSim.Data.PGSQL
{
    public class PGSQLXInventoryData : IXInventoryData
    {
        // private static readonly ILog m_log = LogManager.GetLogger(
        //   MethodBase.GetCurrentMethod().DeclaringType);

        private PGSQLFolderHandler m_Folders;
        private PGSQLItemHandler m_Items;

        public PGSQLXInventoryData(string conn, string realm)
        {
            m_Folders = new PGSQLFolderHandler(conn, "inventoryfolders", "InventoryStore");
            m_Items = new PGSQLItemHandler(conn, "inventoryitems", string.Empty);
        }

        public XInventoryFolder[] GetFolder(string field, string val)
        {
            return m_Folders.Get(field, val);
        }

        public XInventoryFolder[] GetFolders(string[] fields, string[] vals)
        {
            return m_Folders.Get(fields, vals);
        }

        public XInventoryItem[] GetItems(string[] fields, string[] vals)
        {
            return m_Items.Get(fields, vals);
        }

        public bool StoreFolder(XInventoryFolder folder)
        {
            if (folder.folderName.Length > 64)
                folder.folderName = folder.folderName.Substring(0, 64);
            return m_Folders.StoreFolder(folder);
        }

        public bool StoreItem(XInventoryItem item)
        {
            if (item.inventoryName.Length > 64)
                item.inventoryName = item.inventoryName.Substring(0, 64);
            if (item.inventoryDescription.Length > 128)
                item.inventoryDescription = item.inventoryDescription.Substring(0, 128);

            return m_Items.StoreItem(item);
        }

        public bool DeleteFolder(string field, string val)
        {
            return m_Folders.DeleteFolder(field, val);
        }

        public bool DeleteFolders(string[] fields, string[] vals)
        {
            return m_Folders.DeleteFolders(fields, vals);
        }

        public bool DeleteItem(string field, string val)
        {
            return m_Items.DeleteItem(field, val);
        }

        public bool DeleteItems(string[] fields, string[] vals)
        {
            return m_Items.DeleteItems(fields, vals);
        }

        public bool MoveItem(string id, string newParent)
        {
            return m_Items.MoveItem(id, newParent);
        }

        public bool MoveFolder(string id, string newParent)
        {
            return m_Folders.MoveFolder(id, newParent);
        }

        public XInventoryItem[] GetActiveGestures(UUID principalID)
        {
            return m_Items.GetActiveGestures(principalID);
        }

        public int GetAssetPermissions(UUID principalID, UUID assetID)
        {
            return m_Items.GetAssetPermissions(principalID, assetID);
        }

        public string GetTrashFolder(UUID principalID)
        {
            return m_Folders.GetTrashFolder(principalID);
        }
    }

    public class PGSQLItemHandler(string c, string t, string m) : PGSQLInventoryHandler<XInventoryItem>(c, t, m)
    {
        internal bool DeleteItem(string field, string val)
        {
            return base.Delete(field, val);
        }

        internal bool DeleteItems(string[] fields, string[] vals)
        {
            return base.Delete(fields, vals);
        }

        internal bool MoveItem(string idstr, string newParentstr)
        {
            if(!UUID.TryParse(idstr, out UUID id))
                return false;
            if(!UUID.TryParse(newParentstr, out UUID newParent))
                return false;

            XInventoryItem[] retrievedItems = Get(["inventoryID"], [idstr]);
            if (retrievedItems.Length == 0)
                return false;

            UUID oldParent = retrievedItems[0].parentFolderID;

            string query = "UPDATE \"inventoryitems\" SET \"parentFolderID\" = :ParentFolderID WHERE \"inventoryID\" = :InventoryID";

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(m_database.CreateParameter("ParentFolderID", newParent));
                cmd.Parameters.Add(m_database.CreateParameter("InventoryID", id ));

                conn.Open();

                if (cmd.ExecuteNonQuery() == 0)
                    return false;
            }

            IncrementFolderVersion(oldParent);
            IncrementFolderVersion(newParent);

            return true;
        }
        internal XInventoryItem[] GetActiveGestures(string principalID)
        {
            return UUID.TryParse(principalID, out UUID princID) ? GetActiveGestures(princID) : [];
        }

        internal XInventoryItem[] GetActiveGestures(UUID principalID)
        {
            string query = "SELECT \"inventoryID\", \"assetID\", \"assetType\", \"parentFolderID\", \"avatarID\", \"inventoryName\", " +
                           "\"inventoryDescription\", \"inventoryNextPermissions\", \"inventoryCurrentPermissions\", \"invType\", " +
                           "\"creatorID\", \"inventoryBasePermissions\", \"inventoryEveryOnePermissions\", \"salePrice\", \"saleType\", " +
                           "\"creationDate\",\"groupID\", \"groupOwned\", \"flags\", \"inventoryGroupPermissions\" " +
                           "FROM \"inventoryitems\" WHERE \"avatarID\" = :uuid AND \"assetType\" = :type AND (\"flags\" & 1) = 1";

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(m_database.CreateParameter("uuid", principalID));
            cmd.Parameters.Add(m_database.CreateParameter("type", (int)AssetType.Gesture));

            conn.Open();
            return DoQuery(cmd);
        }

        internal int GetAssetPermissions(UUID principalID, UUID assetID)
        {
            string query = $"SELECT bit_or(\"inventoryCurrentPermissions\") AS inventoryCurrentPermissions FROM \"inventoryitems\" " +
                        "WHERE \"avatarID\" = :PrincipalID AND \"assetID\" = :AssetID GROUP BY \"assetID\"";

            int perms = 0;
            try
            {
                using NpgsqlConnection conn = new(m_ConnectionString);
                using NpgsqlCommand cmd = new(query, conn);
                
                cmd.Parameters.Add(m_database.CreateParameter("PrincipalID", principalID));
                cmd.Parameters.Add(m_database.CreateParameter("AssetID", assetID));
                cmd.Connection = conn;
                conn.Open();

                using NpgsqlDataReader reader = cmd.ExecuteReader();

                if (reader.Read())
                    perms = Convert.ToInt32(reader["inventoryCurrentPermissions"]);

                return perms;

            }
            catch (Exception)
            {
                return perms;
            }
        }

        internal bool StoreItem(XInventoryItem item)
        {
            if (!base.Store(item))
                return false;

            IncrementFolderVersion(item.parentFolderID);

            return true;
        }
    }

    public class PGSQLFolderHandler(string c, string t, string m) : PGSQLInventoryHandler<XInventoryFolder>(c, t, m)
    {
        public string GetTrashFolder(UUID principalID)
        {
            UUID folderID = UUID.Zero;

            using NpgsqlConnection dbcon = new(m_connectionString);
            dbcon.Open();

            using (NpgsqlCommand cmd = new())
            {
                cmd.Connection = dbcon;

                cmd.CommandText = "SELECT \"folderID\" FROM \"inventoryfolders\" WHERE \"agentID\" = :agentID AND \"type\" = :trashType AND " +
                    "\"parentFolderID\" = (SELECT \"folderID\" FROM \"inventoryfolders\" WHERE \"agentID\" = :agentID AND \"parentFolderID\" = :zero)";
                cmd.Parameters.AddWithValue(m_database.CreateParameter("agentID", principalID));
                cmd.Parameters.AddWithValue(m_database.CreateParameter("trashType", (int)FolderType.Trash));
                cmd.Parameters.AddWithValue(m_database.CreateParameter("zero", UUID.ZeroString));

                try
                {
                    using NpgsqlDataReader reader = cmd.ExecuteReader();

                    if (reader.Read())
                        folderID = UUID.Parse(Convert.ToString(reader["folderID"]));
                }
                catch (Exception)
                {
                    return string.Empty;
                }
            }

            dbcon.Close();

            return folderID.ToString();
        }

        internal bool DeleteFolder(string field, string val)
        {
            XInventoryFolder[] retrievedFolders = Get([field], [val]);
            if (retrievedFolders.Length == 0)
                return false;

            if (!base.Delete(field, val))
                return false;

            // Don't increment folder version here since Delete(string, string) calls Delete(string[], string[])
            //IncrementFolderVersion(retrievedItems[0].parentFolderID);

            return true;
        }

        internal bool DeleteFolders(string[] fields, string[] vals)
        {
            XInventoryFolder[] retrievedItems = Get(fields, vals);
            if (retrievedItems.Length == 0)
                return false;

            if (!base.Delete(fields, vals))
                return false;

            HashSet<UUID> deletedItemFolderUUIDs = [];

            Array.ForEach<XInventoryFolder>(retrievedItems, i => deletedItemFolderUUIDs.Add(i.parentFolderID));

            foreach (UUID deletedItemFolderUUID in deletedItemFolderUUIDs)
                IncrementFolderVersion(deletedItemFolderUUID);

            return true;
        }

        internal bool MoveFolder(string id, string newParentFolderID)
        {
            if(!UUID.TryParse(id, out UUID foldID))
                return false;

            if(!UUID.TryParse(newParentFolderID, out UUID newPar))
                return false;

            XInventoryFolder[] folders = Get(["folderID"], [id]);

            if (folders.Length == 0)
                return false;

            UUID oldParentFolderUUID = folders[0].parentFolderID;

            string query = "UPDATE \"inventoryfolders\" SET \"parentFolderID\" = :ParentFolderID WHERE \"folderID\" = :folderID";

            try
            {
                using NpgsqlConnection conn = new(m_ConnectionString);
                using NpgsqlCommand cmd = new(query, conn);
                
                cmd.Parameters.Add(m_database.CreateParameter("ParentFolderID", newPar));
                cmd.Parameters.Add(m_database.CreateParameter("folderID", foldID));

                conn.Open();

                if (cmd.ExecuteNonQuery() == 0)
                    return false;

                IncrementFolderVersion(oldParentFolderUUID);
                IncrementFolderVersion(newParentFolderID);
            }
            catch (Exception)
            {
                return false;
            }

            return true;
        }

        internal bool StoreFolder(XInventoryFolder folder)
        {
            if (!base.Store(folder))
                return false;

            IncrementFolderVersion(folder.parentFolderID);

            return true;
        }
    }

    public class PGSQLInventoryHandler<T>(string c, string t, string m) : PGSQLGenericTableHandler<T>(c, t, m) where T: class, new()
    {
        protected bool IncrementFolderVersion(UUID folderID)
        {
            return IncrementFolderVersion(folderID.ToString());
        }

        protected bool IncrementFolderVersion(string folderID)
        {
            //m_log.DebugFormat("[PGSQL ITEM HANDLER]: Incrementing version on folder {0}", folderID);
            //Util.PrintCallStack();

            if(!UUID.TryParse(folderID, out UUID foldID))
                return false;

            string query = "UPDATE \"inventoryfolders\" set version=version+1 WHERE \"folderID\" = :folderID";

            try
            {
                using NpgsqlConnection conn = new(m_ConnectionString);
                using NpgsqlCommand cmd = new(query, conn);

                conn.Open();
                cmd.Parameters.Add(m_database.CreateParameter("folderID", foldID));

                cmd.ExecuteNonQuery();
            }
            catch (Exception)
            {
                return false;
            }

            return true;
        }
    }
}
