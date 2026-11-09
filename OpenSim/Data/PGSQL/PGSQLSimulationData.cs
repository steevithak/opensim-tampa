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
using OpenSim.Data;
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;
using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;

namespace OpenSim.Data.PGSQL
{
    /// <summary>
    /// A PGSQL Interface for the Region Server.
    /// </summary>
    public class PGSQLSimulationData : ISimulationDataStore
    {
        private const string _migrationStore = "RegionStore";

        // private static FileSystemDataStore Instance = new FileSystemDataStore();
        private static readonly ILog m_Log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// The database manager
        /// </summary>
        private PGSQLManager _Database;
        private string m_connectionString;
        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }

        public PGSQLSimulationData()
        {
        }

        public PGSQLSimulationData(string connectionString)
        {
            Initialise(connectionString);
        }

        /// <summary>
        /// Initialises the region datastore
        /// </summary>
        /// <param name="connectionString">The connection string.</param>
        public void Initialise(string connectionString)
        {
            m_connectionString = connectionString;
            _Database = new PGSQLManager(connectionString);

            using (NpgsqlConnection conn = new(connectionString))
            {
                conn.Open();
                //New Migration settings
                Migration m = new(conn, Assembly, "RegionStore");
                m.Update();
            }
        }

        /// <summary>
        /// Dispose the database
        /// </summary>
        public void Dispose() { }

        #region SceneObjectGroup region for loading and Store of the scene.

        /// <summary>
        /// Loads the objects present in the region.
        /// </summary>
        /// <param name="regionUUID">The region UUID.</param>
        /// <returns></returns>
        public List<SceneObjectGroup> LoadObjects(UUID regionUUID)
        {
            UUID lastGroupID = UUID.Zero;

            Dictionary<UUID, SceneObjectPart> prims = [];
            Dictionary<UUID, SceneObjectGroup> objects = [];
            SceneObjectGroup grp = null;

            string query = "SELECT *, " +
                         "CASE WHEN \"prims\".\"UUID\" = \"prims\".\"SceneGroupID\" THEN 0 ELSE 1 END AS sort " +
                         "FROM \"prims\" " +
                         "LEFT JOIN \"primshapes\" ON \"prims\".\"UUID\" = \"primshapes\".\"UUID\" " +
                         "WHERE \"RegionUUID\" = :RegionUUID " +
                         "ORDER BY \"SceneGroupID\" ASC, sort ASC, \"LinkNumber\" ASC";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand command = new(query, conn);
            
            command.Parameters.Add(_Database.CreateParameter("regionUUID", regionUUID));
            conn.Open();

            using NpgsqlDataReader reader = command.ExecuteReader();

            while (reader.Read())
            {
                SceneObjectPart sceneObjectPart = BuildPrim(reader);
                if (reader["Shape"] is DBNull)
                    sceneObjectPart.Shape = PrimitiveBaseShape.Default;
                else
                    sceneObjectPart.Shape = BuildShape(reader);

                prims[sceneObjectPart.UUID] = sceneObjectPart;

                UUID groupID = new UUID((Guid)reader["SceneGroupID"]);

                if (groupID != lastGroupID) // New SOG
                {
                    if (grp != null)
                        objects[grp.UUID] = grp;

                    lastGroupID = groupID;

                    // There sometimes exist OpenSim bugs that 'orphan groups' so that none of the prims are
                    // recorded as the root prim (for which the UUID must equal the persisted group UUID).  In
                    // this case, force the UUID to be the same as the group UUID so that at least these can be
                    // deleted (we need to change the UUID so that any other prims in the linkset can also be
                    // deleted).
                    if (!groupID.IsZero() && sceneObjectPart.UUID.NotEqual(groupID))
                    {
                        m_Log.WarnFormat("[REGION DB]: Found root prim {0} {1} at {2} where group was actually {3}.  Forcing UUID to group UUID",
                            sceneObjectPart.Name, sceneObjectPart.UUID, sceneObjectPart.GroupPosition, groupID);

                        sceneObjectPart.UUID = groupID;
                    }

                    grp = new SceneObjectGroup(sceneObjectPart);
                    if (reader["lnkstBinData"] is not DBNull)
                    {
                        byte[] data = (byte[])reader["lnkstBinData"];
                        grp.LinksetData = LinksetData.FromBin(data);
                    }
                    if (reader["StartStr"] is not DBNull)
                    {
                        grp.RezStringParameter = (string)reader["StartStr"];
                    }
                }
                else
                {
                    // Black magic to preserve link numbers
                    // Why is this needed, fix this in AddPart method.
                    int link = sceneObjectPart.LinkNum;

                    grp.AddPart(sceneObjectPart);

                    if (link != 0)
                        sceneObjectPart.LinkNum = link;
                }
            }

            if (grp != null)
                objects[grp.UUID] = grp;

            // Instead of attempting to LoadItems on every prim,
            // most of which probably have no items... get a
            // list from DB of all prims which have items and
            // LoadItems only on those
            List<SceneObjectPart> primsWithInventory = [];
            query = "SELECT DISTINCT \"primID\" FROM \"primitems\"";

            using NpgsqlCommand cmd = new(query, conn);
            
            reader.Close();
            using NpgsqlDataReader itemReader = cmd.ExecuteReader();

            while (itemReader.Read())
            {
                if (itemReader["primID"] is not DBNull)
                {
                    if (UUID.TryParse(itemReader["primID"].ToString(), out UUID primID) &&
                            prims.TryGetValue(primID, out SceneObjectPart sop))
                    {
                        primsWithInventory.Add(sop);
                    }
                }
            }
            
            LoadItems(primsWithInventory);

            m_Log.DebugFormat("[REGION DB]: Loaded {0} objects using {1} prims", objects.Count, prims.Count);

            return new List<SceneObjectGroup>(objects.Values);
        }

        /// <summary>
        /// Load in the prim's persisted inventory.
        /// </summary>
        /// <param name="allPrims">all prims with inventory on a region</param>
        private void LoadItems(List<SceneObjectPart> allPrimsWithInventory)
        {
            string query = "SELECT * FROM \"primitems\" WHERE \"primID\" = :PrimID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand command = new(query, conn);
            conn.Open();
            foreach (SceneObjectPart objectPart in allPrimsWithInventory)
            {
                command.Parameters.Clear();
                command.Parameters.Add(_Database.CreateParameter("PrimID", objectPart.UUID));

                List<TaskInventoryItem> inventory = [];

                using NpgsqlDataReader reader = command.ExecuteReader();
                
                while (reader.Read())
                {
                    TaskInventoryItem item = BuildItem(reader);

                    item.ParentID = objectPart.UUID; // Values in database are
                                                     // often wrong
                    inventory.Add(item);
                }

                objectPart.Inventory.RestoreInventoryItems(inventory);
            }
        }

        /// <summary>
        /// Stores all object's details apart from inventory
        /// </summary>
        /// <param name="obj"></param>
        /// <param name="regionUUID"></param>
        public void StoreObject(SceneObjectGroup obj, UUID regionUUID)
        {
            //_Log.DebugFormat("[PGSQL]: Adding/Changing SceneObjectGroup: {0} to region: {1}, object has {2} prims.", obj.UUID, regionUUID, obj.Parts.Length);

            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();
            NpgsqlTransaction transaction = conn.BeginTransaction();

            try
            {
                foreach (SceneObjectPart sceneObjectPart in obj.Parts)
                {
                    //Update prim
                    using (NpgsqlCommand sqlCommand = conn.CreateCommand())
                    {
                        sqlCommand.Transaction = transaction;
                        try
                        {
                            StoreSceneObjectPrim(sceneObjectPart, sqlCommand, obj.UUID, regionUUID);
                        }
                        catch (NpgsqlException sqlEx)
                        {
                            m_Log.ErrorFormat("[REGION DB]: Store SceneObjectPrim SQL error: {0}", sqlEx.Message);
                            throw;
                        }
                    }

                    //Update primshapes
                    using (NpgsqlCommand sqlCommand = conn.CreateCommand())
                    {
                        sqlCommand.Transaction = transaction;
                        try
                        {
                            StoreSceneObjectPrimShapes(sceneObjectPart, sqlCommand, obj.UUID, regionUUID);
                        }
                        catch (NpgsqlException sqlEx)
                        {
                            m_Log.ErrorFormat("[REGION DB]: Store SceneObjectPrimShapes SQL error: {0}", sqlEx.Message);
                            throw;
                        }
                    }
                }

                transaction.Commit();
            }
            catch (Exception ex)
            {
                m_Log.ErrorFormat("[REGION DB]: Store SceneObjectGroup error: {0}, Rolling back...", ex.Message);
                try
                {
                    transaction.Rollback();
                }
                catch (Exception ex2)
                {
                    //Show error
                    m_Log.InfoFormat("[REGION DB]: Rollback of SceneObjectGroup store transaction failed with error: {0}", ex2.Message);

                }
            }
        }

        /// <summary>
        /// Stores the prim of the sceneobjectpart.
        /// </summary>
        /// <param name="sceneObjectPart">The sceneobjectpart or prim.</param>
        /// <param name="sqlCommand">The SQL command with the transaction.</param>
        /// <param name="sceneGroupID">The scenegroup UUID.</param>
        /// <param name="regionUUID">The region UUID.</param>
        private void StoreSceneObjectPrim(SceneObjectPart sceneObjectPart, NpgsqlCommand sqlCommand, UUID sceneGroupID, UUID regionUUID)
        {
            //Big query to update or insert a new prim.

            string queryPrims = @"
            INSERT INTO ""prims"" (
            ""UUID"", ""CreationDate"", ""Name"", ""Text"", ""Description"", ""SitName"", ""TouchName"", ""ObjectFlags"", ""OwnerMask"",
            ""NextOwnerMask"", ""GroupMask"", ""EveryoneMask"", ""BaseMask"", ""PositionX"", ""PositionY"", ""PositionZ"", ""GroupPositionX"",
            ""GroupPositionY"", ""GroupPositionZ"", ""VelocityX"", ""VelocityY"", ""VelocityZ"", ""AngularVelocityX"", ""AngularVelocityY"",
            ""AngularVelocityZ"", ""AccelerationX"", ""AccelerationY"", ""AccelerationZ"", ""RotationX"", ""RotationY"", ""RotationZ"",
            ""RotationW"", ""SitTargetOffsetX"", ""SitTargetOffsetY"", ""SitTargetOffsetZ"", ""SitTargetOrientW"", ""SitTargetOrientX"",
            ""SitTargetOrientY"", ""SitTargetOrientZ"", ""RegionUUID"", ""CreatorID"", ""OwnerID"", ""GroupID"", ""LastOwnerID"",
            ""SceneGroupID"", ""PayPrice"", ""PayButton1"", ""PayButton2"", ""PayButton3"", ""PayButton4"", ""LoopedSound"",
            ""LoopedSoundGain"", ""TextureAnimation"", ""CameraEyeOffsetX"", ""CameraEyeOffsetY"", ""CameraEyeOffsetZ"", ""CameraAtOffsetX"",
            ""CameraAtOffsetY"", ""CameraAtOffsetZ"", ""ForceMouselook"", ""ScriptAccessPin"", ""AllowedDrop"", ""DieAtEdge"", ""SalePrice"",
            ""SaleType"", ""ColorR"", ""ColorG"", ""ColorB"", ""ColorA"", ""ParticleSystem"", ""ClickAction"", ""Material"",
            ""CollisionSound"", ""CollisionSoundVolume"", ""PassTouches"", ""LinkNumber"", ""MediaURL"", ""DynAttrs"", ""PhysicsShapeType"",
            ""Density"", ""GravityModifier"", ""Friction"", ""Restitution"", ""PassCollisions"", ""RotationAxisLocks"", ""RezzerID"",
            ""Vehicle"", ""PhysInertia"",""standtargetx"", ""standtargety"", ""standtargetz"", ""sitactrange"", ""pseudocrc"",
            ""sopanims"",""lnkstBinData"", ""StartStr""
            ) VALUES (
            :UUID, :CreationDate, :Name, :Text, :Description, :SitName, :TouchName, :ObjectFlags, :OwnerMask, :NextOwnerMask, :GroupMask,
            :EveryoneMask, :BaseMask, :PositionX, :PositionY, :PositionZ, :GroupPositionX, :GroupPositionY, :GroupPositionZ, :VelocityX,
            :VelocityY, :VelocityZ, :AngularVelocityX, :AngularVelocityY, :AngularVelocityZ, :AccelerationX, :AccelerationY, :AccelerationZ,
            :RotationX, :RotationY, :RotationZ, :RotationW, :SitTargetOffsetX, :SitTargetOffsetY, :SitTargetOffsetZ, :SitTargetOrientW,
            :SitTargetOrientX, :SitTargetOrientY, :SitTargetOrientZ, :RegionUUID, :CreatorID, :OwnerID, :GroupID, :LastOwnerID, :SceneGroupID,
            :PayPrice, :PayButton1, :PayButton2, :PayButton3, :PayButton4, :LoopedSound, :LoopedSoundGain, :TextureAnimation,
            :CameraEyeOffsetX, :CameraEyeOffsetY, :CameraEyeOffsetZ, :CameraAtOffsetX, :CameraAtOffsetY, :CameraAtOffsetZ,
            :ForceMouselook, :ScriptAccessPin, :AllowedDrop, :DieAtEdge, :SalePrice, :SaleType, :ColorR, :ColorG, :ColorB, :ColorA,
            :ParticleSystem, :ClickAction, :Material, :CollisionSound, :CollisionSoundVolume, :PassTouches, :LinkNumber, :MediaURL, :DynAttrs,
            :PhysicsShapeType, :Density, :GravityModifier, :Friction, :Restitution, :PassCollisions, :RotationAxisLocks, :RezzerID, :Vehicle,
            :PhysInertia, :standtargetx, :standtargety, :standtargetz,:sitactrange, :pseudocrc, :sopanims, :lnkstBinData, :StartStr )
            ON CONFLICT (""UUID"") DO UPDATE SET
            ""CreationDate"" = EXCLUDED.""CreationDate"", ""Name"" = EXCLUDED.""Name"", ""Text"" = EXCLUDED.""Text"",
            ""Description"" = EXCLUDED.""Description"", ""SitName"" = EXCLUDED.""SitName"", ""TouchName"" = EXCLUDED.""TouchName"",
            ""ObjectFlags"" = EXCLUDED.""ObjectFlags"", ""OwnerMask"" = EXCLUDED.""OwnerMask"", ""NextOwnerMask"" = EXCLUDED.""NextOwnerMask"",
            ""GroupMask"" = EXCLUDED.""GroupMask"", ""EveryoneMask"" = EXCLUDED.""EveryoneMask"", ""BaseMask"" = EXCLUDED.""BaseMask"",
            ""PositionX"" = EXCLUDED.""PositionX"", ""PositionY"" = EXCLUDED.""PositionY"", ""PositionZ"" = EXCLUDED.""PositionZ"",
            ""GroupPositionX"" = EXCLUDED.""GroupPositionX"", ""GroupPositionY"" = EXCLUDED.""GroupPositionY"", ""GroupPositionZ"" = EXCLUDED.""GroupPositionZ"",
            ""VelocityX"" = EXCLUDED.""VelocityX"", ""VelocityY"" = EXCLUDED.""VelocityY"", ""VelocityZ"" = EXCLUDED.""VelocityZ"",
            ""AngularVelocityX"" = EXCLUDED.""AngularVelocityX"", ""AngularVelocityY"" = EXCLUDED.""AngularVelocityY"", ""AngularVelocityZ"" = EXCLUDED.""AngularVelocityZ"",
            ""AccelerationX"" = EXCLUDED.""AccelerationX"", ""AccelerationY"" = EXCLUDED.""AccelerationY"", ""AccelerationZ"" = EXCLUDED.""AccelerationZ"",
            ""RotationX"" = EXCLUDED.""RotationX"", ""RotationY"" = EXCLUDED.""RotationY"", ""RotationZ"" = EXCLUDED.""RotationZ"", ""RotationW"" = EXCLUDED.""RotationW"",
            ""SitTargetOffsetX"" = EXCLUDED.""SitTargetOffsetX"", ""SitTargetOffsetY"" = EXCLUDED.""SitTargetOffsetY"", ""SitTargetOffsetZ"" = EXCLUDED.""SitTargetOffsetZ"",
            ""SitTargetOrientW"" = EXCLUDED.""SitTargetOrientW"", ""SitTargetOrientX"" = EXCLUDED.""SitTargetOrientX"", ""SitTargetOrientY"" = EXCLUDED.""SitTargetOrientY"",
            ""SitTargetOrientZ"" = EXCLUDED.""SitTargetOrientZ"", ""RegionUUID"" = EXCLUDED.""RegionUUID"", ""CreatorID"" = EXCLUDED.""CreatorID"",
            ""OwnerID"" = EXCLUDED.""OwnerID"", ""GroupID"" = EXCLUDED.""GroupID"", ""LastOwnerID"" = EXCLUDED.""LastOwnerID"",
            ""SceneGroupID"" = EXCLUDED.""SceneGroupID"", ""PayPrice"" = EXCLUDED.""PayPrice"",
            ""PayButton1"" = EXCLUDED.""PayButton1"", ""PayButton2"" = EXCLUDED.""PayButton2"",
            ""PayButton3"" = EXCLUDED.""PayButton3"", ""PayButton4"" = EXCLUDED.""PayButton4"",
            ""LoopedSound"" = EXCLUDED.""LoopedSound"", ""LoopedSoundGain"" = EXCLUDED.""LoopedSoundGain"",
            ""TextureAnimation"" = EXCLUDED.""TextureAnimation"",
            ""CameraEyeOffsetX"" = EXCLUDED.""CameraEyeOffsetX"", ""CameraEyeOffsetY"" = EXCLUDED.""CameraEyeOffsetY"", ""CameraEyeOffsetZ"" = EXCLUDED.""CameraEyeOffsetZ"",
            ""CameraAtOffsetX"" = EXCLUDED.""CameraAtOffsetX"", ""CameraAtOffsetY"" = EXCLUDED.""CameraAtOffsetY"", ""CameraAtOffsetZ"" = EXCLUDED.""CameraAtOffsetZ"",
            ""ForceMouselook"" = EXCLUDED.""ForceMouselook"", ""ScriptAccessPin"" = EXCLUDED.""ScriptAccessPin"",
            ""AllowedDrop"" = EXCLUDED.""AllowedDrop"", ""DieAtEdge"" = EXCLUDED.""DieAtEdge"",
            ""SalePrice"" = EXCLUDED.""SalePrice"", ""SaleType"" = EXCLUDED.""SaleType"",
            ""ColorR"" = EXCLUDED.""ColorR"", ""ColorG"" = EXCLUDED.""ColorG"", ""ColorB"" = EXCLUDED.""ColorB"", ""ColorA"" = EXCLUDED.""ColorA"",
            ""PhysicsShapeType"" = EXCLUDED.""PhysicsShapeType"", ""Density"" = EXCLUDED.""Density"",
            ""GravityModifier"" = EXCLUDED.""GravityModifier"", ""Friction"" = EXCLUDED.""Friction"", ""Restitution"" = EXCLUDED.""Restitution"",
            ""PassCollisions"" = EXCLUDED.""PassCollisions"", ""RotationAxisLocks"" = EXCLUDED.""RotationAxisLocks"",
            ""RezzerID"" = EXCLUDED.""RezzerID"", ""ParticleSystem"" = EXCLUDED.""ParticleSystem"",
            ""ClickAction"" = EXCLUDED.""ClickAction"", ""Material"" = EXCLUDED.""Material"", ""CollisionSound"" = EXCLUDED.""CollisionSound"",
            ""CollisionSoundVolume"" = EXCLUDED.""CollisionSoundVolume"", ""PassTouches"" = EXCLUDED.""PassTouches"",
            ""LinkNumber"" = EXCLUDED.""LinkNumber"", ""MediaURL"" = EXCLUDED.""MediaURL"", ""DynAttrs"" = EXCLUDED.""DynAttrs"",
            ""Vehicle"" = EXCLUDED.""Vehicle"", ""PhysInertia"" = EXCLUDED.""PhysInertia"", 
            ""standtargetx"" = EXCLUDED.""standtargetx"", ""standtargety"" = EXCLUDED.""standtargety"", ""standtargetz"" = EXCLUDED.""standtargetz"",
            ""sitactrange"" = EXCLUDED.""sitactrange"", ""pseudocrc"" = EXCLUDED.""pseudocrc"", ""sopanims"" = EXCLUDED.""sopanims"",
            ""lnkstBinData"" = EXCLUDED.""lnkstBinData"", ""StartStr"" = EXCLUDED.""StartStr"" ";

            //Set commandtext.
            sqlCommand.CommandText = queryPrims;
            //Add parameters
            sqlCommand.Parameters.AddRange(CreatePrimParameters(sceneObjectPart, sceneGroupID, regionUUID));

            //Execute the query. If it fails then error is trapped in calling function
            sqlCommand.ExecuteNonQuery();
        }

        /// <summary>
        /// Stores the scene object prim shapes.
        /// </summary>
        /// <param name="sceneObjectPart">The sceneobjectpart containing prim shape.</param>
        /// <param name="sqlCommand">The SQL command with the transaction.</param>
        /// <param name="sceneGroupID">The scenegroup UUID.</param>
        /// <param name="regionUUID">The region UUID.</param>
        private void StoreSceneObjectPrimShapes(SceneObjectPart sceneObjectPart, NpgsqlCommand sqlCommand, UUID sceneGroupID, UUID regionUUID)
        {
            //Big query to or insert or update primshapes

            string queryPrimShapes = @"
            INSERT INTO ""primshapes"" (
            ""UUID"", ""Shape"", ""ScaleX"", ""ScaleY"", ""ScaleZ"", ""PCode"", ""PathBegin"", ""PathEnd"", ""PathScaleX"", ""PathScaleY"", ""PathShearX"", ""PathShearY"",
            ""PathSkew"", ""PathCurve"", ""PathRadiusOffset"", ""PathRevolutions"", ""PathTaperX"", ""PathTaperY"", ""PathTwist"", ""PathTwistBegin"", ""ProfileBegin"",
            ""ProfileEnd"", ""ProfileCurve"", ""ProfileHollow"", ""Texture"", ""ExtraParams"", ""State"", ""Media"", ""MatOvrd""
            ) VALUES (
            :UUID, :Shape, :ScaleX, :ScaleY, :ScaleZ, :PCode, :PathBegin, :PathEnd, :PathScaleX, :PathScaleY, :PathShearX, :PathShearY,
            :PathSkew, :PathCurve, :PathRadiusOffset, :PathRevolutions, :PathTaperX, :PathTaperY, :PathTwist, :PathTwistBegin, :ProfileBegin,
            :ProfileEnd, :ProfileCurve, :ProfileHollow, :Texture, :ExtraParams, :State, :Media, :MatOvrd )
            ON CONFLICT (""UUID"") DO UPDATE SET 
            ""Shape"" = EXCLUDED.""Shape"", ""ScaleX"" = EXCLUDED.""ScaleX"", ""ScaleY"" = EXCLUDED.""ScaleY"", ""ScaleZ"" = EXCLUDED.""ScaleZ"",
            ""PCode"" = EXCLUDED.""PCode"", ""PathBegin"" = EXCLUDED.""PathBegin"", ""PathEnd"" = EXCLUDED.""PathEnd"",
            ""PathScaleX"" = EXCLUDED.""PathScaleX"", ""PathScaleY"" = EXCLUDED.""PathScaleY"", ""PathShearX"" = EXCLUDED.""PathShearX"",
            ""PathShearY"" = EXCLUDED.""PathShearY"", ""PathSkew"" = EXCLUDED.""PathSkew"", ""PathCurve"" = EXCLUDED.""PathCurve"",
            ""PathRadiusOffset"" = EXCLUDED.""PathRadiusOffset"", ""PathRevolutions"" = EXCLUDED.""PathRevolutions"",
            ""PathTaperX"" = EXCLUDED.""PathTaperX"", ""PathTaperY"" = EXCLUDED.""PathTaperY"", ""PathTwist"" = EXCLUDED.""PathTwist"",
            ""PathTwistBegin"" = EXCLUDED.""PathTwistBegin"", ""ProfileBegin"" = EXCLUDED.""ProfileBegin"",
            ""ProfileEnd"" = EXCLUDED.""ProfileEnd"", ""ProfileCurve"" = EXCLUDED.""ProfileCurve"", ""ProfileHollow"" = EXCLUDED.""ProfileHollow"",
            ""Texture"" = EXCLUDED.""Texture"", ""ExtraParams"" = EXCLUDED.""ExtraParams"", ""State"" = EXCLUDED.""State"",
            ""Media"" = EXCLUDED.""Media"", ""MatOvrd"" = EXCLUDED.""MatOvrd"" ";

            //Set commandtext.
            sqlCommand.CommandText = queryPrimShapes;

            //Add parameters
            sqlCommand.Parameters.AddRange(CreatePrimShapeParameters(sceneObjectPart, sceneGroupID, regionUUID));

            //Execute the query. If it fails then error is trapped in calling function
            sqlCommand.ExecuteNonQuery();

        }

        /// <summary>
        /// Removes a object from the database.
        /// Meaning removing it from tables Prims, PrimShapes and PrimItems
        /// </summary>
        /// <param name="objectID">id of scenegroup</param>
        /// <param name="regionUUID">regionUUID (is this used anyway</param>
        public void RemoveObject(UUID objectID, UUID regionUUID)
        {
            //_Log.InfoFormat("[PGSQL]: Removing obj: {0} from region: {1}", objectID, regionUUID);

            //Remove from prims and primsitem table
            string primsQuery = "DELETE FROM \"prims\" WHERE \"SceneGroupID\" = :objectID";
            string primItemsQuery = "DELETE FROM \"primitems\" WHERE \"primID\" in (SELECT \"UUID\" FROM PRIMS WHERE \"SceneGroupID\" = :objectID)";
            string primShapesQuery = "DELETE FROM \"primshapes\" WHERE \"UUID\" in (SELECT \"UUID\" FROM PRIMS WHERE \"SceneGroupID\" = :objectID)";

            lock (_Database)
            {
                //Using the non transaction mode.
                using NpgsqlConnection conn = new(m_connectionString);
                conn.Open();
                using NpgsqlTransaction transaction = conn.BeginTransaction();

                using (NpgsqlCommand cmd = new(primShapesQuery, conn, transaction))
                {
                    cmd.Parameters.Add(_Database.CreateParameter("objectID", objectID));
                    cmd.ExecuteNonQuery();
                }
                using (NpgsqlCommand cmd = new(primItemsQuery, conn, transaction))
                {
                    cmd.Parameters.Add(_Database.CreateParameter("objectID", objectID));
                    cmd.ExecuteNonQuery();
                }
                using (NpgsqlCommand cmd = new(primsQuery, conn, transaction))
                {
                    cmd.Parameters.Add(_Database.CreateParameter("objectID", objectID));
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
            }
        }

        /// <summary>
        /// Store the inventory of a prim. Warning deletes everything first and then adds all again.
        /// </summary>
        /// <param name="primID"></param>
        /// <param name="items"></param>
        public void StorePrimInventory(UUID primID, ICollection<TaskInventoryItem> items)
        {
            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();

            using NpgsqlTransaction transaction = conn.BeginTransaction();

            // Bail early on empty inventory
            if (items.Count == 0)
            {
                using NpgsqlCommand cmd = new("DELETE FROM \"primitems\" WHERE \"primID\" = :primID", conn, transaction);
                
                cmd.Parameters.Add(_Database.CreateParameter("primID", primID));
                cmd.ExecuteNonQuery();
                transaction.Commit();
                return;
            }

            // Small sets are fine, we only care about large set writes
            if (items.Count < 30)
            {
                using NpgsqlCommand cmd = new("DELETE FROM \"primitems\" WHERE \"primID\" = :primID", conn, transaction);

                cmd.Parameters.Add(_Database.CreateParameter("primID", primID));

                cmd.ExecuteNonQuery();

                cmd.Parameters.Clear();
                cmd.CommandText = @"INSERT INTO ""primitems"" (
                                 ""itemID"", ""primID"", ""assetID"", ""parentFolderID"", ""invType"", ""assetType"", ""name"", 
                                 ""description"", ""creationDate"", ""creatorID"", ""ownerID"", ""lastOwnerID"", ""groupID"", 
                                 ""nextPermissions"", ""currentPermissions"", ""basePermissions"",
                                 ""everyonePermissions"", ""groupPermissions"", ""flags"")
                                 VALUES (:itemID, :primID, :assetID, :parentFolderID, :invType, :assetType, :name, :description, 
                                 :creationDate, :creatorID, :ownerID, :lastOwnerID, :groupID, :nextPermissions, :currentPermissions, 
                                 :basePermissions, :everyonePermissions, :groupPermissions, :flags)";

                foreach (TaskInventoryItem item in items)
                {
                    cmd.Parameters.Clear();
                    cmd.Parameters.AddRange(CreatePrimInventoryParameters(item));
                    cmd.ExecuteNonQuery();
                }
            }
            else
            {
                // Read first and build what we have present
                Dictionary<UUID, TaskInventoryItem> inventory = [];

                using NpgsqlCommand cmd = new("SELECT * FROM \"primitems\" WHERE \"primID\" = :primID", conn, transaction);

                cmd.Parameters.Add(_Database.CreateParameter("primID", primID));

                using (NpgsqlDataReader reader = cmd.ExecuteReader())
                {
                    while (reader.Read())
                    {
                        TaskInventoryItem item = BuildItem(reader);

                        item.ParentID = primID; // Values in database are often wrong
                        inventory.Add(item.ItemID, item);
                    }
                }

                cmd.Parameters.Clear();
                cmd.CommandText = @"INSERT INTO ""primitems"" (
                                 ""itemID"", ""primID"", ""assetID"", ""parentFolderID"", ""invType"", ""assetType"", ""name"", 
                                 ""description"", ""creationDate"", ""creatorID"", ""ownerID"", ""lastOwnerID"", ""groupID"", 
                                 ""nextPermissions"", ""currentPermissions"", ""basePermissions"",
                                 ""everyonePermissions"", ""groupPermissions"", ""flags"")
                                 VALUES (:itemID, :primID, :assetID, :parentFolderID, :invType, :assetType, :name, :description, 
                                 :creationDate, :creatorID, :ownerID, :lastOwnerID, :groupID, :nextPermissions, :currentPermissions, 
                                 :basePermissions, :everyonePermissions, :groupPermissions, :flags) ON CONFLICT(""itemID"") DO UPDATE SET 
                                 ""assetID"" = EXCLUDED.""assetID"", ""parentFolderID"" = EXCLUDED.""parentFolderID"", 
                                 ""invType"" = EXCLUDED.""invType"", ""assetType"" = EXCLUDED.""assetType"", ""name"" = EXCLUDED.""name"", 
                                 ""description"" = EXCLUDED.""description"", ""creationDate"" = EXCLUDED.""creationDate"", 
                                 ""creatorID"" = EXCLUDED.""creatorID"", ""ownerID"" = EXCLUDED.""ownerID"", 
                                 ""lastOwnerID"" = EXCLUDED.""lastOwnerID"", ""groupID"" = EXCLUDED.""groupID"", 
                                 ""nextPermissions"" = EXCLUDED.""nextPermissions"", ""currentPermissions"" = EXCLUDED.""currentPermissions"", 
                                 ""basePermissions"" = EXCLUDED.""basePermissions"", ""everyonePermissions"" = EXCLUDED.""everyonePermissions"", 
                                 ""groupPermissions"" = EXCLUDED.""groupPermissions"", ""flags"" = EXCLUDED.""flags""";

                // Then we update what needs changing based on the new list
                foreach (TaskInventoryItem item in items)
                {
                    if (inventory.Remove(item.ItemID, out TaskInventoryItem value))
                    {
                        if (value.DBEquals(item))
                            continue;
                    }

                    cmd.Parameters.Clear();

                    cmd.Parameters.AddRange(CreatePrimInventoryParameters(item));

                    cmd.ExecuteNonQuery();
                }

                // Whatever is left is no longer required so remove from database
                if (inventory.Count > 0)
                {
                    // On small scale we can batch delete, otherwise chunking or delete separately
                    if (inventory.Count < 50)
                    {
                        cmd.Parameters.Clear();
                        cmd.CommandText = "DELETE FROM \"primitems\" WHERE \"primID\" = :primID AND \"itemID\" = ANY(:ids)";

                        cmd.Parameters.Add(_Database.CreateParameter("primID", primID));
                        cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid)
                        {
                            Value = inventory.Keys.Select(u => u.Guid).ToArray()
                        });
                        cmd.ExecuteNonQuery();
                    }
                    else
                    {
                        foreach (KeyValuePair<UUID, TaskInventoryItem> item in inventory)
                        {
                            cmd.Parameters.Clear();
                            cmd.CommandText = "DELETE FROM \"primitems\" WHERE \"primID\" = :primID AND \"itemID\" = :itemID";
                            cmd.Parameters.Add(_Database.CreateParameter("primID", primID));
                            cmd.Parameters.Add(_Database.CreateParameter("itemID", item.Value.ItemID));

                            cmd.ExecuteNonQuery();
                        }
                    }
                }
            }
        
            transaction.Commit();
        }

        #endregion

        /// <summary>
        /// Loads the terrain map.
        /// </summary>
        /// <param name="regionID">regionID.</param>
        /// <returns></returns>
        public double[,] LoadTerrain(UUID regionID)
        {
            double[,] ret = null;
            TerrainData terrData = LoadTerrain(regionID, (int)Constants.RegionSize, (int)Constants.RegionSize, (int)Constants.RegionHeight);
            if (terrData != null)
                ret = terrData.GetDoubles();
            return ret;
        }

        // Returns 'null' if region not found
        public TerrainData LoadTerrain(UUID regionID, int pSizeX, int pSizeY, int pSizeZ)
        {
            TerrainData terrData = null;

            string query = "SELECT \"RegionUUID\", \"Revision\", \"Heightfield\" FROM \"terrain\" " +
                           "WHERE \"RegionUUID\" = :RegionUUID ORDER BY \"Revision\" DESC LIMIT 1; ";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);

            // PGSqlParameter param = new PGSqlParameter();
            cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", regionID));
            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();
            
            int rev;
            if (reader.Read())
            {
                rev = Convert.ToInt32(reader["Revision"]);
                if ((reader["Heightfield"] != DBNull.Value))
                {
                    byte[] blob = (byte[])reader["Heightfield"];
                    terrData = TerrainData.CreateFromDatabaseBlobFactory(pSizeX, pSizeY, pSizeZ, rev, blob);
                }
            }
            else
            {
                m_Log.Info("[REGION DB]: No terrain found for region");
                return null;
            }
            m_Log.Info("[REGION DB]: Loaded terrain revision r" + rev);  
            
            return terrData;
        }

        public TerrainData LoadBakedTerrain(UUID regionID, int pSizeX, int pSizeY, int pSizeZ)
        {
            TerrainData terrData = null;

            string query = "SELECT \"RegionUUID\", \"Revision\", \"Heightfield\" FROM \"bakedterrain\" " +
                           "WHERE \"RegionUUID\" = :RegionUUID; ";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);
            
            // PGSqlParameter param = new PGSqlParameter();
            cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", regionID));
            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            int rev;
            if (reader.Read())
            {
                rev = Convert.ToInt32(reader["Revision"]);
                if ((reader["Heightfield"] != DBNull.Value))
                {
                    byte[] blob = (byte[])reader["Heightfield"];
                    terrData = TerrainData.CreateFromDatabaseBlobFactory(pSizeX, pSizeY, pSizeZ, rev, blob);
                }
            }

            return terrData;
        }

        // Legacy entry point for when terrain was always a 256x256 heightmap
        public void StoreTerrain(double[,] terrain, UUID regionID)
        {
            StoreTerrain(new TerrainData(terrain), regionID);
        }

        /// <summary>
        /// Stores the terrain map to DB.
        /// </summary>
        /// <param name="terrain">terrain map data.</param>
        /// <param name="regionID">regionID.</param>
        public void StoreTerrain(TerrainData terrData, UUID regionID)
        {
            terrData.GetDatabaseBlob(out int terrainDBRevision, out Array terrainDBblob);

            string query = "INSERT INTO \"terrain\" (\"RegionUUID\", \"Revision\", \"Heightfield\") VALUES (:RegionUUID, :Revision, :Heightfield) " +
                           "ON CONFLICT (\"RegionUUID\") DO UPDATE SET \"Revision\" = EXCLUDED.\"Revision\" + 1, " +
                           "\"Heightfield\" = EXCLUDED.\"Heightfield\"";

            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();
            using NpgsqlTransaction transaction = conn.BeginTransaction();
        
            using (NpgsqlCommand cmd = new(query, conn, transaction))
            {
                cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", regionID));
                cmd.Parameters.Add(_Database.CreateParameter("Revision", terrainDBRevision));
                cmd.Parameters.Add(_Database.CreateParameter("Heightfield", terrainDBblob));
                cmd.ExecuteNonQuery();
            }

            transaction.Commit();
            m_Log.InfoFormat("[REGION DB PGSQL]: Stored terrain id = {0}, terrainSize = <{1},{2}>", regionID, terrData.SizeX, terrData.SizeY);
        }

        /// <summary>
        /// Stores the baked terrain map to DB.
        /// </summary>
        /// <param name="terrain">terrain map data.</param>
        /// <param name="regionID">regionID.</param>
        public void StoreBakedTerrain(TerrainData terrData, UUID regionID)
        {
            terrData.GetDatabaseBlob(out int terrainDBRevision, out Array terrainDBblob);

            string query = "INSERT INTO \"bakedterrain\" (\"RegionUUID\", \"Revision\", \"Heightfield\") VALUES (:RegionUUID, :Revision, :Heightfield) " +
                           "ON CONFLICT (\"RegionUUID\") DO UPDATE SET \"Revision\" = EXCLUDED.\"Revision\" + 1, " +
                           "\"Heightfield\" = EXCLUDED.\"Heightfield\"";

            using (NpgsqlConnection conn = new(m_connectionString))
            {
                using NpgsqlCommand cmd = new(query, conn);

                cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", regionID));
                cmd.Parameters.Add(_Database.CreateParameter("Revision", terrainDBRevision));
                cmd.Parameters.Add(_Database.CreateParameter("Heightfield", terrainDBblob));
                conn.Open();
                cmd.ExecuteNonQuery();

                m_Log.InfoFormat("[REGION DB PGSQL]: Stored bakedterrain id = {0}, terrainSize = <{1},{2}>", regionID, terrData.SizeX, terrData.SizeY);
            }
        }

        /// <summary>
        /// Loads all the land objects of a region.
        /// </summary>
        /// <param name="regionUUID">The region UUID.</param>
        /// <returns></returns>
        public List<LandData> LoadLandObjects(UUID regionUUID)
        {
            List<LandData> LandDataForRegion = [];

            string query = "SELECT * FROM \"land\" WHERE \"RegionUUID\" = :RegionUUID";

            using (NpgsqlConnection conn = new(m_connectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", regionUUID));
                conn.Open();

                using NpgsqlDataReader readerLandData = cmd.ExecuteReader();

                while (readerLandData.Read())
                {
                    LandDataForRegion.Add(BuildLandData(readerLandData));
                }
            }

            //Retrieve all accesslist data for all landdata
            foreach (LandData LandData in LandDataForRegion)
            {
                query = $"SELECT * FROM \"landaccesslist\" WHERE \"LandUUID\" = :LandUUID";

                using NpgsqlConnection conn = new(m_connectionString);
                using NpgsqlCommand cmd = new(query, conn);

                cmd.Parameters.Add(_Database.CreateParameter("LandUUID", LandData.GlobalID));
                conn.Open();

                using NpgsqlDataReader readerAccessList = cmd.ExecuteReader();

                while (readerAccessList.Read())
                {
                    LandData.ParcelAccessList.Add(BuildLandAccessData(readerAccessList));
                }
            }

            //Return data
            return LandDataForRegion;
        }

        /// <summary>
        /// Stores land object with landaccess list.
        /// </summary>
        /// <param name="parcel">parcel data.</param>
        public void StoreLandObject(ILandObject parcel)
        {
            //As this is only one record in land table I just delete all and then add a new record.
            //As the delete landaccess is already in the pgsql code

            //Delete old values
            RemoveLandObject(parcel.LandData.GlobalID);

            //Insert new values
            string landQuery = @"INSERT INTO ""land"" (
                 ""UUID"", ""RegionUUID"", ""LocalLandID"", ""Bitmap"", ""Name"", ""Description"", ""OwnerUUID"", ""IsGroupOwned"", ""Area"", 
                 ""AuctionID"", ""Category"", ""ClaimDate"", ""ClaimPrice"", ""GroupUUID"", ""SalePrice"", ""LandStatus"", ""LandFlags"", 
                 ""LandingType"", ""MediaAutoScale"", ""MediaTextureUUID"", ""MediaURL"", ""MusicURL"", ""PassHours"", ""PassPrice"",
                 ""SnapshotUUID"", ""UserLocationX"", ""UserLocationY"", ""UserLocationZ"", ""UserLookAtX"", ""UserLookAtY"", ""UserLookAtZ"",
                 ""AuthbuyerID"", ""OtherCleanTime"", ""Dwell"", ""MediaType"", ""MediaDescription"", ""MediaSize"", ""MediaLoop"", ""ObscureMusic"",
                 ""ObscureMedia"", ""SeeAVs"", ""AnyAVSounds"", ""GroupAVSounds"", ""environment"")
                VALUES
                (:UUID, :RegionUUID, :LocalLandID, :Bitmap, :Name, :Description, :OwnerUUID, :IsGroupOwned, :Area, :AuctionID, :Category, 
                 :ClaimDate, :ClaimPrice, :GroupUUID, :SalePrice, :LandStatus, :LandFlags, :LandingType, :MediaAutoScale, :MediaTextureUUID, 
                 :MediaURL, :MusicURL, :PassHours, :PassPrice, :SnapshotUUID, :UserLocationX, :UserLocationY, :UserLocationZ, :UserLookAtX, 
                 :UserLookAtY, :UserLookAtZ, :AuthbuyerID, :OtherCleanTime, :Dwell, :MediaType, :MediaDescription, 
                 :MediaWidth::text || ',' || :MediaHeight::text, :MediaLoop, :ObscureMusic, :ObscureMedia, :SeeAVs::int::smallint,
                 :AnyAVSounds::int::smallint, :GroupAVSounds::int::smallint, :environment)";

            string accessQuery = "INSERT INTO \"landaccesslist\" (\"LandUUID\", \"AccessUUID\", \"Flags\", \"Expires\") " +
                    "VALUES (:LandUUID, :AccessUUID, :Flags, :Expires)";

            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();
            using NpgsqlTransaction transaction = conn.BeginTransaction();

            using (NpgsqlCommand cmd = new(landQuery, conn, transaction))
            {
                cmd.Parameters.AddRange(CreateLandParameters(parcel.LandData, parcel.RegionUUID));
                cmd.ExecuteNonQuery();
            }

            using (NpgsqlCommand cmd = new(accessQuery, conn, transaction))
            {
                foreach (LandAccessEntry parcelAccessEntry in parcel.LandData.ParcelAccessList)
                {
                    cmd.Parameters.AddRange(CreateLandAccessParameters(parcelAccessEntry, parcel.LandData.GlobalID));

                    cmd.ExecuteNonQuery();
                    cmd.Parameters.Clear();
                }
            }

            transaction.Commit();
        }

        /// <summary>
        /// Removes a land object from DB.
        /// </summary>
        /// <param name="globalID">UUID of landobject</param>
        public void RemoveLandObject(UUID globalID)
        {
            string landQuery = "DELETE FROM \"land\" WHERE \"UUID\" = :UUID";
            string accessQuery = "DELETE FROM \"landaccesslist\" WHERE \"LandUUID\" = :UUID";

            using NpgsqlConnection conn = new(m_connectionString);
            conn.Open();
            using NpgsqlTransaction transaction = conn.BeginTransaction();
        
            using (NpgsqlCommand del = new(landQuery, conn, transaction))
            {
                del.Parameters.Add(_Database.CreateParameter("UUID", globalID));
                del.ExecuteNonQuery();
            }
        
            using (NpgsqlCommand del = new(accessQuery, conn, transaction))
            {
                del.Parameters.Add(_Database.CreateParameter("UUID", globalID));
                del.ExecuteNonQuery();
            }
        
            transaction.Commit();
        }

        #region Environment Settings
        public string LoadRegionEnvironmentSettings(UUID regionUUID)
        {
            string query = "SELECT * FROM \"regionenvironment\" WHERE \"region_id\" = :region_id";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(_Database.CreateParameter("region_id", regionUUID));
            conn.Open();

            using NpgsqlDataReader result = cmd.ExecuteReader();

            return !result.Read() ? string.Empty : Convert.ToString(result["llsd_settings"]);
        }

        public void StoreRegionEnvironmentSettings(UUID regionUUID, string settings)
        {
            string query = "INSERT INTO \"regionenvironment\" (\"region_id\", \"llsd_settings\") VALUES (:region_id, :llsd_settings)" +
                           "ON CONFLICT (\"region_id\") DO UPDATE SET \"llsd_settings\" = EXCLUDED.\"llsd_settings\";";

            using (NpgsqlConnection conn = new(m_connectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(_Database.CreateParameter("region_id", regionUUID));
                cmd.Parameters.Add(_Database.CreateParameter("llsd_settings", settings));
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        public void RemoveRegionEnvironmentSettings(UUID regionUUID)
        {
            string query = "DELETE FROM \"regionenvironment\" WHERE \"region_id\" = :region_id ;";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(_Database.CreateParameter("region_id", regionUUID));

            conn.Open();
            cmd.ExecuteNonQuery();
        }
        #endregion

        /// <summary>
        /// Loads the settings of a region.
        /// </summary>
        /// <param name="regionUUID">The region UUID.</param>
        /// <returns></returns>
        public RegionSettings LoadRegionSettings(UUID regionUUID)
        {
            RegionSettings regionSettings = null;
            string query = "SELECT * FROM \"regionsettings\" WHERE \"regionUUID\" = :regionUUID";

            using (NpgsqlConnection conn = new(m_connectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(_Database.CreateParameter("regionUUID", regionUUID));
                conn.Open();
                using (NpgsqlDataReader reader = cmd.ExecuteReader())
                {
                    if (reader.Read())
                    {
                        regionSettings = BuildRegionSettings(reader);
                        regionSettings.OnSave += StoreRegionSettings;
                    }
                }
                if (regionSettings != null)
                {
                    LoadSpawnPoints(regionSettings);
                    return regionSettings;
                }
            }

            //If we reach this point then there are new region settings for that region
            regionSettings = new RegionSettings() { RegionUUID = regionUUID };
            regionSettings.OnSave += StoreRegionSettings;

            //Store new values
            // StoreNewRegionSettings(regionSettings);
            StoreRegionSettings(regionSettings);

            LoadSpawnPoints(regionSettings);

            return regionSettings;
        }

        /// <summary>
        /// Store region settings
        /// </summary>
        /// <param name="regionSettings">region settings.</param>
        public void StoreRegionSettings(RegionSettings regionSettings)
        {
            string query = @"
                         INSERT INTO ""regionsettings"" ( ""regionUUID"", ""block_terraform"", ""block_fly"", ""allow_damage"",
                         ""restrict_pushing"", ""allow_land_resell"", ""allow_land_join_divide"", ""block_show_in_search"",
                         ""agent_limit"", ""object_bonus"", ""maturity"", ""disable_scripts"", ""disable_collisions"",
                         ""disable_physics"", ""terrain_texture_1"", ""terrain_texture_2"", ""terrain_texture_3"", ""terrain_texture_4"",
                         ""elevation_1_nw"", ""elevation_2_nw"", ""elevation_1_ne"", ""elevation_2_ne"",
                         ""elevation_1_se"", ""elevation_2_se"", ""elevation_1_sw"", ""elevation_2_sw"",
                         ""water_height"", ""terrain_raise_limit"", ""terrain_lower_limit"", ""use_estate_sun"", ""fixed_sun"",
                         ""sun_position"", ""covenant"", ""covenant_datetime"", ""Sandbox"",
                         ""sunvectorx"", ""sunvectory"", ""sunvectorz"", ""loaded_creation_datetime"", ""loaded_creation_id"",
                         ""map_tile_ID"", ""block_search"", ""casino"", ""TelehubObject"", ""parcel_tile_ID"", ""cacheID"",
                         ""TerrainPBR1"", ""TerrainPBR2"", ""TerrainPBR3"", ""TerrainPBR4"")
                         VALUES
                         (:RegionUUID, :block_terraform, :block_fly, :allow_damage, :restrict_pushing, :allow_land_resell,
                         :allow_land_join_divide, :block_show_in_search, :agent_limit, :object_bonus, :maturity, :disable_scripts,
                         :disable_collisions, :disable_physics, :terrain_texture_1, :terrain_texture_2, :terrain_texture_3,
                         :terrain_texture_4, :elevation_1_nw, :elevation_2_nw, :elevation_1_ne, :elevation_2_ne, :elevation_1_se,
                         :elevation_2_se, :elevation_1_sw, :elevation_2_sw, :water_height, :terrain_raise_limit, :terrain_lower_limit,
                         :use_estate_sun, :fixed_sun, :sun_position, :covenant, :covenant_datetime, :Sandbox, :sunvectorx,
                         :sunvectory, :sunvectorz, :Loaded_Creation_DateTime, :Loaded_Creation_ID, :map_tile_ID,
                         :block_search, :casino, :TelehubObject, :ParcelImageID, :cacheID, :TerrainPBR1, :TerrainPBR2,
                         :TerrainPBR3, :TerrainPBR4)
                         ON CONFLICT (""regionUUID"") DO UPDATE SET
                         ""block_terraform"" = EXCLUDED.""block_terraform"",
                         ""block_fly"" = EXCLUDED.""block_fly"", ""allow_damage"" = EXCLUDED.""allow_damage"",
                         ""restrict_pushing"" = EXCLUDED.""restrict_pushing"", ""allow_land_resell"" = EXCLUDED.""allow_land_resell"",
                         ""allow_land_join_divide"" = EXCLUDED.""allow_land_join_divide"", ""block_show_in_search"" = EXCLUDED.""block_show_in_search"",
                         ""agent_limit"" = EXCLUDED.""agent_limit"", ""object_bonus"" = EXCLUDED.""object_bonus"", ""maturity"" = EXCLUDED.""maturity"",
                         ""disable_scripts"" = EXCLUDED.""disable_scripts"", ""disable_collisions"" = EXCLUDED.""disable_collisions"",
                         ""disable_physics"" = EXCLUDED.""disable_physics"",
                         ""terrain_texture_1"" = EXCLUDED.""terrain_texture_1"", ""terrain_texture_2"" = EXCLUDED.""terrain_texture_2"",
                         ""terrain_texture_3"" = EXCLUDED.""terrain_texture_3"", ""terrain_texture_4"" = EXCLUDED.""terrain_texture_4"",
                         ""elevation_1_nw"" = EXCLUDED.""elevation_1_nw"", ""elevation_2_nw"" = EXCLUDED.""elevation_2_nw"",
                         ""elevation_1_ne"" = EXCLUDED.""elevation_1_ne"", ""elevation_2_ne"" = EXCLUDED.""elevation_2_ne"",
                         ""elevation_1_se"" = EXCLUDED.""elevation_1_se"", ""elevation_2_se"" = EXCLUDED.""elevation_2_se"",
                         ""elevation_1_sw"" = EXCLUDED.""elevation_1_sw"", ""elevation_2_sw"" = EXCLUDED.""elevation_2_sw"",
                         ""water_height"" = EXCLUDED.""water_height"",
                         ""terrain_raise_limit"" = EXCLUDED.""terrain_raise_limit"", ""terrain_lower_limit"" = EXCLUDED.""terrain_lower_limit"",
                         ""use_estate_sun"" = EXCLUDED.""use_estate_sun"", ""fixed_sun"" = EXCLUDED.""fixed_sun"",
                         ""sun_position"" = EXCLUDED.""sun_position"", ""covenant"" = EXCLUDED.""covenant"", ""covenant_datetime"" = EXCLUDED.""covenant_datetime"",
                         ""Sandbox"" = EXCLUDED.""Sandbox"", ""sunvectorx"" = EXCLUDED.""sunvectorx"", ""sunvectory"" = EXCLUDED.""sunvectory"",
                         ""sunvectorz"" = EXCLUDED.""sunvectorz"", ""loaded_creation_datetime"" = EXCLUDED.""loaded_creation_datetime"",
                         ""loaded_creation_id"" = EXCLUDED.""loaded_creation_id"", ""map_tile_ID"" = EXCLUDED.""map_tile_ID"",
                         ""block_search"" = EXCLUDED.""block_search"", ""casino"" = EXCLUDED.""casino"",
                         ""TelehubObject"" = EXCLUDED.""TelehubObject"", ""parcel_tile_ID"" = EXCLUDED.""parcel_tile_ID"",
                         ""cacheID"" = EXCLUDED.""cacheID"",
                         ""TerrainPBR1"" = EXCLUDED.""TerrainPBR1"", ""TerrainPBR2"" = EXCLUDED.""TerrainPBR2"",
                         ""TerrainPBR3"" = EXCLUDED.""TerrainPBR3"", ""TerrainPBR4"" = EXCLUDED.""TerrainPBR4"" ";

            using (NpgsqlConnection conn = new(m_connectionString))
            {
                conn.Open();
                using NpgsqlTransaction transaction = conn.BeginTransaction();
                using NpgsqlCommand command = new(query, conn, transaction);
                try
                {
                    command.Parameters.AddRange(CreateRegionSettingParameters(regionSettings));
                    command.ExecuteNonQuery();
                    command.Transaction.Commit();
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                    command.Transaction.Rollback();
                    throw;
                }
            }
            
            SaveSpawnPoints(regionSettings);
        }

        public void Shutdown()
        {
            //Not used??
        }

        #region Private DataRecord conversion methods

        /// <summary>
        /// Builds the region settings from a datarecod.
        /// </summary>
        /// <param name="row">datarecord with regionsettings.</param>
        /// <returns></returns>
        private static RegionSettings BuildRegionSettings(IDataRecord row)
        {
            //TODO change this is some more generic code so we doesnt have to change it every time a new field is added?
            RegionSettings newSettings = new()
            {
                RegionUUID = new UUID((Guid)row["regionUUID"]),
                BlockTerraform = Convert.ToBoolean(row["block_terraform"]),
                AllowDamage = Convert.ToBoolean(row["allow_damage"]),
                BlockFly = Convert.ToBoolean(row["block_fly"]),
                RestrictPushing = Convert.ToBoolean(row["restrict_pushing"]),
                AllowLandResell = Convert.ToBoolean(row["allow_land_resell"]),
                AllowLandJoinDivide = Convert.ToBoolean(row["allow_land_join_divide"]),
                BlockShowInSearch = Convert.ToBoolean(row["block_show_in_search"]),
                AgentLimit = Convert.ToInt32(row["agent_limit"]),
                ObjectBonus = Convert.ToDouble(row["object_bonus"]),
                Maturity = Convert.ToInt32(row["maturity"]),
                DisableScripts = Convert.ToBoolean(row["disable_scripts"]),
                DisableCollisions = Convert.ToBoolean(row["disable_collisions"]),
                DisablePhysics = Convert.ToBoolean(row["disable_physics"]),
                TerrainTexture1 = new UUID((Guid)row["terrain_texture_1"]),
                TerrainTexture2 = new UUID((Guid)row["terrain_texture_2"]),
                TerrainTexture3 = new UUID((Guid)row["terrain_texture_3"]),
                TerrainTexture4 = new UUID((Guid)row["terrain_texture_4"]),
                Elevation1NW = Convert.ToDouble(row["elevation_1_nw"]),
                Elevation2NW = Convert.ToDouble(row["elevation_2_nw"]),
                Elevation1NE = Convert.ToDouble(row["elevation_1_ne"]),
                Elevation2NE = Convert.ToDouble(row["elevation_2_ne"]),
                Elevation1SE = Convert.ToDouble(row["elevation_1_se"]),
                Elevation2SE = Convert.ToDouble(row["elevation_2_se"]),
                Elevation1SW = Convert.ToDouble(row["elevation_1_sw"]),
                Elevation2SW = Convert.ToDouble(row["elevation_2_sw"]),
                WaterHeight = Convert.ToDouble(row["water_height"]),
                TerrainRaiseLimit = Convert.ToDouble(row["terrain_raise_limit"]),
                TerrainLowerLimit = Convert.ToDouble(row["terrain_lower_limit"]),
                UseEstateSun = Convert.ToBoolean(row["use_estate_sun"]),
                Sandbox = Convert.ToBoolean(row["Sandbox"]),
                FixedSun = Convert.ToBoolean(row["fixed_sun"]),
                SunPosition = Convert.ToDouble(row["sun_position"]),
                SunVector = new Vector3(Convert.ToSingle(row["sunvectorx"]),
                                        Convert.ToSingle(row["sunvectory"]),
                                        Convert.ToSingle(row["sunvectorz"])),
                Covenant = new UUID((Guid)row["covenant"]),
                CovenantChangedDateTime = Convert.ToInt32(row["covenant_datetime"]),
                LoadedCreationDateTime = Convert.ToInt32(row["loaded_creation_datetime"]),

                LoadedCreationID = ((row["loaded_creation_id"] is DBNull) ? string.Empty : (string)row["loaded_creation_id"]),

                TerrainPBR1 = new UUID((Guid)row["TerrainPBR1"]),
                TerrainPBR2 = new UUID((Guid)row["TerrainPBR2"]),
                TerrainPBR3 = new UUID((Guid)row["TerrainPBR3"]),
                TerrainPBR4 = new UUID((Guid)row["TerrainPBR4"]),

                TerrainImageID = new UUID((string)row["map_tile_ID"]),
                ParcelImageID = new UUID((Guid)row["parcel_tile_ID"]),
                TelehubObject = new UUID((Guid)row["TelehubObject"])
            };

            if (row["cacheID"] is not DBNull)
                newSettings.CacheID = new UUID((Guid)row["cacheID"]);

            return newSettings;
        }

        /// <summary>
        /// Builds the land data from a datarecord.
        /// </summary>
        /// <param name="row">datarecord with land data</param>
        /// <returns></returns>
        private static LandData BuildLandData(NpgsqlDataReader row)
        {
            LandData newData = new()
            {
                GlobalID = new UUID((Guid)row["UUID"]),
                LocalID = Convert.ToInt32(row["LocalLandID"]),

                // Bitmap is a byte[512]
                Bitmap = (Byte[])row["Bitmap"],

                Name = (string)row["Name"],
                Description = (string)row["Description"],
                OwnerID = new UUID((Guid)row["OwnerUUID"]),
                IsGroupOwned = Convert.ToBoolean(row["IsGroupOwned"]),
                Area = Convert.ToInt32(row["Area"]),
                AuctionID = Convert.ToUInt32(row["AuctionID"]), //Unemplemented
                Category = (ParcelCategory)Convert.ToInt32(row["Category"]),
                //Enum libsecondlife.Parcel.ParcelCategory
                ClaimDate = Convert.ToInt32(row["ClaimDate"]),
                ClaimPrice = Convert.ToInt32(row["ClaimPrice"]),
                GroupID = new UUID((Guid)row["GroupUUID"]),
                SalePrice = Convert.ToInt32(row["SalePrice"]),
                Status = (ParcelStatus)Convert.ToInt32(row["LandStatus"]),
                //Enum. libsecondlife.Parcel.ParcelStatus
                Flags = Convert.ToUInt32(row["LandFlags"]),
                LandingType = Convert.ToByte(row["LandingType"]),
                MediaAutoScale = Convert.ToByte(row["MediaAutoScale"]),
                MediaID = new UUID((Guid)row["MediaTextureUUID"]),
                MediaURL = (string)row["MediaURL"],
                MusicURL = (string)row["MusicURL"],
                PassHours = Convert.ToSingle(row["PassHours"]),
                PassPrice = Convert.ToInt32(row["PassPrice"]),

                //            UUID authedbuyer;
                //            UUID snapshotID;
                //
                //            if (UUID.TryParse((string)row["AuthBuyerID"], out authedbuyer))
                //                newData.AuthBuyerID = authedbuyer;
                //
                //            if (UUID.TryParse((string)row["SnapshotUUID"], out snapshotID))
                //                newData.SnapshotID = snapshotID;
                AuthBuyerID = new UUID((Guid)row["AuthbuyerID"]),
                SnapshotID = new UUID((Guid)row["SnapshotUUID"]),

                OtherCleanTime = Convert.ToInt32(row["OtherCleanTime"]),
                Dwell = Convert.ToSingle(row["Dwell"]),

                ParcelAccessList = new List<LandAccessEntry>(),
                MediaDescription = (string)row["MediaDescription"],
                MediaType = (string)row["MediaType"],

                MediaLoop = Convert.ToBoolean(row["MediaLoop"]),
                ObscureMusic = Convert.ToBoolean(row["ObscureMusic"]),
                ObscureMedia = Convert.ToBoolean(row["ObscureMedia"]),

                SeeAVs = Convert.ToBoolean(row["SeeAVs"]),
                AnyAVSounds = Convert.ToBoolean(row["AnyAVSounds"]),
                GroupAVSounds = Convert.ToBoolean(row["GroupAVSounds"])
            };

            try
            {
                newData.UserLocation =
                    new Vector3(Convert.ToSingle(row["UserLocationX"]), Convert.ToSingle(row["UserLocationY"]),
                                  Convert.ToSingle(row["UserLocationZ"]));
                newData.UserLookAt =
                    new Vector3(Convert.ToSingle(row["UserLookAtX"]), Convert.ToSingle(row["UserLookAtY"]),
                                  Convert.ToSingle(row["UserLookAtZ"]));
            }
            catch (InvalidCastException)
            {
                newData.UserLocation = Vector3.Zero;
                newData.UserLookAt = Vector3.Zero;
                m_Log.ErrorFormat("[PARCEL]: unable to get parcel telehub settings for {0}", newData.Name);
            }

            string[] sizes = ((string)row["MediaSize"]).Split(',');
            if (sizes.Length > 1)
            {
                newData.MediaWidth = Convert.ToInt32(sizes[0]);
                newData.MediaHeight = Convert.ToInt32(sizes[1]);
            }

            if (row["environment"] is DBNull)
            {
                newData.Environment = null;
                newData.EnvironmentVersion = -1;
            }
            else
            {
                string env = (string)row["environment"];
                if (string.IsNullOrEmpty(env))
                {
                    newData.Environment = null;
                    newData.EnvironmentVersion = -1;
                }
                else
                {
                    try
                    {
                        ViewerEnvironment VEnv = ViewerEnvironment.FromOSDString(env);
                        newData.Environment = VEnv;
                        newData.EnvironmentVersion = VEnv.version;
                    }
                    catch
                    {
                        newData.Environment = null;
                        newData.EnvironmentVersion = -1;
                    }
                }
            }

            return newData;
        }

        /// <summary>
        /// Builds the landaccess data from a data record.
        /// </summary>
        /// <param name="row">datarecord with landaccess data</param>
        /// <returns></returns>
        private static LandAccessEntry BuildLandAccessData(NpgsqlDataReader row)
        {
            LandAccessEntry entry = new()
            {
                AgentID = new UUID((Guid)row["AccessUUID"]),
                Flags = (AccessList)Convert.ToInt32(row["Flags"]),
                Expires = Convert.ToInt32(row["Expires"])
            };
            return entry;
        }

        /// <summary>
        /// Builds the prim from a datarecord.
        /// </summary>
        /// <param name="primRow">datarecord</param>
        /// <returns></returns>
        private static SceneObjectPart BuildPrim(NpgsqlDataReader primRow)
        {
            SceneObjectPart prim = new()
            {
                UUID = new UUID((Guid)primRow["UUID"]),
                // explicit conversion of integers is required, which sort
                // of sucks.  No idea if there is a shortcut here or not.
                CreationDate = Convert.ToInt32(primRow["CreationDate"]),
                Name = (string)primRow["Name"],
                // various text fields
                Text = (string)primRow["Text"],
                Color = Color.FromArgb(Convert.ToInt32(primRow["ColorA"]),
                                            Convert.ToInt32(primRow["ColorR"]),
                                            Convert.ToInt32(primRow["ColorG"]),
                                            Convert.ToInt32(primRow["ColorB"])),
                Description = (string)primRow["Description"],
                SitName = (string)primRow["SitName"],
                TouchName = (string)primRow["TouchName"],
                // permissions
                Flags = (PrimFlags)Convert.ToUInt32(primRow["ObjectFlags"]),
                //prim.creatorID = new UUID((Guid)primRow["creatorID"]);
                CreatorIdentification = (string)primRow["CreatorID"].ToString(),
                OwnerID = new UUID((Guid)primRow["OwnerID"]),
                GroupID = new UUID((Guid)primRow["GroupID"]),
                LastOwnerID = new UUID((Guid)primRow["LastOwnerID"]),

                SitActiveRange = Convert.ToSingle(primRow["sitactrange"]),

                PayPrice = [Convert.ToInt32(primRow["PayPrice"]),
                            Convert.ToInt32(primRow["PayButton1"]), Convert.ToInt32(primRow["PayButton2"]),
                            Convert.ToInt32(primRow["PayButton3"]), Convert.ToInt32(primRow["PayButton4"])],

                Sound = new UUID((Guid)primRow["LoopedSound"]),
                SoundGain = Convert.ToSingle(primRow["LoopedSoundGain"]),

                RezzerID = ((primRow["RezzerID"] != DBNull.Value) ? new UUID((Guid)primRow["RezzerID"]) : UUID.Zero),

                OwnerMask = Convert.ToUInt32(primRow["OwnerMask"]),
                NextOwnerMask = Convert.ToUInt32(primRow["NextOwnerMask"]),
                GroupMask = Convert.ToUInt32(primRow["GroupMask"]),
                EveryoneMask = Convert.ToUInt32(primRow["EveryoneMask"]),
                BaseMask = Convert.ToUInt32(primRow["BaseMask"]),

                // vectors
                OffsetPosition = new Vector3(Convert.ToSingle(primRow["PositionX"]),
                                             Convert.ToSingle(primRow["PositionY"]),
                                             Convert.ToSingle(primRow["PositionZ"])),

                GroupPosition = new Vector3(Convert.ToSingle(primRow["GroupPositionX"]),
                                            Convert.ToSingle(primRow["GroupPositionY"]),
                                            Convert.ToSingle(primRow["GroupPositionZ"])),

                Velocity = new Vector3(Convert.ToSingle(primRow["VelocityX"]),
                                       Convert.ToSingle(primRow["VelocityY"]),
                                       Convert.ToSingle(primRow["VelocityZ"])),

                AngularVelocity = new Vector3(Convert.ToSingle(primRow["AngularVelocityX"]),
                                              Convert.ToSingle(primRow["AngularVelocityY"]),
                                              Convert.ToSingle(primRow["AngularVelocityZ"])),

                Acceleration = new Vector3(Convert.ToSingle(primRow["AccelerationX"]),
                                           Convert.ToSingle(primRow["AccelerationY"]),
                                           Convert.ToSingle(primRow["AccelerationZ"])),

                // quaternions
                RotationOffset = new Quaternion(Convert.ToSingle(primRow["RotationX"]),
                                                Convert.ToSingle(primRow["RotationY"]),
                                                Convert.ToSingle(primRow["RotationZ"]),
                                                Convert.ToSingle(primRow["RotationW"])),

                SitTargetPositionLL = new Vector3(Convert.ToSingle(primRow["SitTargetOffsetX"]),
                                                  Convert.ToSingle(primRow["SitTargetOffsetY"]),
                                                  Convert.ToSingle(primRow["SitTargetOffsetZ"])),

                SitTargetOrientationLL = new Quaternion(Convert.ToSingle(primRow["SitTargetOrientX"]),
                                                        Convert.ToSingle(primRow["SitTargetOrientY"]),
                                                        Convert.ToSingle(primRow["SitTargetOrientZ"]),
                                                        Convert.ToSingle(primRow["SitTargetOrientW"])),

                StandOffset = new Vector3(Convert.ToSingle(primRow["standtargetx"]),
                                          Convert.ToSingle(primRow["standtargety"]),
                                          Convert.ToSingle(primRow["standtargetz"])),

                ScriptAccessPin = Convert.ToInt32(primRow["ScriptAccessPin"]),

                SalePrice = Convert.ToInt32(primRow["SalePrice"]),
                ObjectSaleType = Convert.ToByte(primRow["SaleType"]),
                
                Material = Convert.ToByte(primRow["Material"]),

                CollisionSound = new UUID((Guid)primRow["CollisionSound"]),
                CollisionSoundVolume = Convert.ToSingle(primRow["CollisionSoundVolume"]),
                
                PassTouches = (bool)primRow["PassTouches"],
                PassCollisions = (bool)primRow["PassCollisions"],

                PhysicsShapeType = Convert.ToByte(primRow["PhysicsShapeType"]),
                Density = Convert.ToSingle(primRow["Density"]),
                GravityModifier = Convert.ToSingle(primRow["GravityModifier"]),
                Friction = Convert.ToSingle(primRow["Friction"]),
                Restitution = Convert.ToSingle(primRow["Restitution"]),
                RotationAxisLocks = Convert.ToByte(primRow["RotationAxisLocks"]),

                DynAttrs = ((primRow["DynAttrs"] is not DBNull && (string)primRow["DynAttrs"] != "") ? DAMap.FromXml((string)primRow["DynAttrs"]) : null)
            };

            if (prim.Sound.IsZero())
                prim.SoundFlags = 0;
            else
                prim.SoundFlags = 1; // If it's persisted at all, it's looped

            if (!(primRow["TextureAnimation"] is DBNull))
                prim.TextureAnimation = (Byte[])primRow["TextureAnimation"];
            if (!(primRow["ParticleSystem"] is DBNull))
                prim.ParticleSystem = (Byte[])primRow["ParticleSystem"];

            prim.SetCameraEyeOffset(new Vector3(
                                        Convert.ToSingle(primRow["CameraEyeOffsetX"]),
                                        Convert.ToSingle(primRow["CameraEyeOffsetY"]),
                                        Convert.ToSingle(primRow["CameraEyeOffsetZ"])
                                        ));

            prim.SetCameraAtOffset(new Vector3(
                                       Convert.ToSingle(primRow["CameraAtOffsetX"]),
                                       Convert.ToSingle(primRow["CameraAtOffsetY"]),
                                       Convert.ToSingle(primRow["CameraAtOffsetZ"])
                                       ));

            if (Convert.ToInt16(primRow["ForceMouselook"]) != 0)
                prim.SetForceMouselook(true);

            if (Convert.ToInt16(primRow["AllowedDrop"]) != 0)
                prim.AllowedDrop = true;

            if (Convert.ToInt16(primRow["DieAtEdge"]) != 0)
                prim.DIE_AT_EDGE = true;

            if (primRow["ClickAction"] is not DBNull)
                prim.ClickAction = Convert.ToByte(primRow["ClickAction"]);

            if (primRow["MediaURL"] is not DBNull)
                prim.MediaUrl = (string)primRow["MediaURL"];

            SOPVehicle vehicle = null;
            if (primRow["Vehicle"] is not DBNull)
            {
                vehicle = SOPVehicle.FromXml2(primRow["Vehicle"].ToString());
                if (vehicle != null)
                    prim.VehicleParams = vehicle;
            }

            PhysicsInertiaData pdata = null;
            if (primRow["PhysInertia"] is not DBNull)
                pdata = PhysicsInertiaData.FromXml2(primRow["PhysInertia"].ToString());
            prim.PhysicsInertia = pdata;

            int pseudocrc = Convert.ToInt32(primRow["pseudocrc"]);
            if(pseudocrc != 0)
                prim.PseudoCRC = pseudocrc;

            if (primRow["sopanims"] is not DBNull)
            {
                byte[] data = (byte[])primRow["sopanims"];
                if (data.Length > 0)
                    prim.DeSerializeAnimations(data);
                else
                    prim.Animations = null;
            }
            else
            {
                prim.Animations = null;
            }

            return prim;
        }

        /// <summary>
        /// Builds the prim shape from a datarecord.
        /// </summary>
        /// <param name="shapeRow">The row.</param>
        /// <returns></returns>
        private static PrimitiveBaseShape BuildShape(NpgsqlDataReader shapeRow)
        {
            PrimitiveBaseShape baseShape = new()
            {
                Scale = new Vector3((float)Convert.ToDouble(shapeRow["ScaleX"]),
                                    (float)Convert.ToDouble(shapeRow["ScaleY"]),
                                    (float)Convert.ToDouble(shapeRow["ScaleZ"])),

                // paths
                PCode = Convert.ToByte(shapeRow["PCode"]),
                PathBegin = Convert.ToUInt16(shapeRow["PathBegin"]),
                PathEnd = Convert.ToUInt16(shapeRow["PathEnd"]),
                PathScaleX = Convert.ToByte(shapeRow["PathScaleX"]),
                PathScaleY = Convert.ToByte(shapeRow["PathScaleY"]),
                PathShearX = Convert.ToByte(shapeRow["PathShearX"]),
                PathShearY = Convert.ToByte(shapeRow["PathShearY"]),
                PathSkew = Convert.ToSByte(shapeRow["PathSkew"]),
                PathCurve = Convert.ToByte(shapeRow["PathCurve"]),
                PathRadiusOffset = Convert.ToSByte(shapeRow["PathRadiusOffset"]),
                PathRevolutions = Convert.ToByte(shapeRow["PathRevolutions"]),
                PathTaperX = Convert.ToSByte(shapeRow["PathTaperX"]),
                PathTaperY = Convert.ToSByte(shapeRow["PathTaperY"]),
                PathTwist = Convert.ToSByte(shapeRow["PathTwist"]),
                PathTwistBegin = Convert.ToSByte(shapeRow["PathTwistBegin"]),
                // profile
                ProfileBegin = Convert.ToUInt16(shapeRow["ProfileBegin"]),
                ProfileEnd = Convert.ToUInt16(shapeRow["ProfileEnd"]),
                ProfileCurve = Convert.ToByte(shapeRow["ProfileCurve"]),
                ProfileHollow = Convert.ToUInt16(shapeRow["ProfileHollow"])
            };

            byte[] textureEntry = (byte[])shapeRow["Texture"];
            baseShape.TextureEntry = textureEntry;

            baseShape.ExtraParams = (byte[])shapeRow["ExtraParams"];

            try
            {
                baseShape.State = Convert.ToByte(shapeRow["State"]);
            }
            catch (InvalidCastException)
            {
            }

            if (shapeRow["Media"] is not System.DBNull)
            {
                baseShape.Media = PrimitiveBaseShape.MediaList.FromXml((string)shapeRow["Media"]);
            }

            if (shapeRow["MatOvrd"] is not System.DBNull)
                baseShape.RenderMaterialsOvrFromRawBin((byte[])shapeRow["MatOvrd"]);
            else
                baseShape.RenderMaterialsOvrFromRawBin(null);

            return baseShape;
        }

        /// <summary>
        /// Build a prim inventory item from the persisted data.
        /// </summary>
        /// <param name="inventoryRow"></param>
        /// <returns></returns>
        private static TaskInventoryItem BuildItem(NpgsqlDataReader inventoryRow)
        {
            TaskInventoryItem taskItem = new()
            {
                ItemID = new UUID((Guid)inventoryRow["itemID"]),
                ParentPartID = new UUID((Guid)inventoryRow["primID"]),
                AssetID = new UUID((Guid)inventoryRow["assetID"]),
                ParentID = new UUID((Guid)inventoryRow["parentFolderID"]),

                InvType = Convert.ToInt32(inventoryRow["invType"]),
                Type = Convert.ToInt32(inventoryRow["assetType"]),

                Name = (string)inventoryRow["name"],
                Description = (string)inventoryRow["description"],
                CreationDate = Convert.ToUInt32(inventoryRow["creationDate"]),
                //taskItem.creatorID = new UUID((Guid)inventoryRow["creatorID"]);
                CreatorIdentification = (string)inventoryRow["creatorID"].ToString(),
                OwnerID = new UUID((Guid)inventoryRow["ownerID"]),
                LastOwnerID = new UUID((Guid)inventoryRow["lastOwnerID"]),
                GroupID = new UUID((Guid)inventoryRow["groupID"]),

                NextPermissions = Convert.ToUInt32(inventoryRow["nextPermissions"]),
                CurrentPermissions = Convert.ToUInt32(inventoryRow["currentPermissions"]),
                BasePermissions = Convert.ToUInt32(inventoryRow["basePermissions"]),
                EveryonePermissions = Convert.ToUInt32(inventoryRow["everyonePermissions"]),
                GroupPermissions = Convert.ToUInt32(inventoryRow["groupPermissions"]),
                Flags = Convert.ToUInt32(inventoryRow["flags"])
            };

            return taskItem;
        }

        #endregion

        #region Create parameters methods

        /// <summary>
        /// Creates the prim inventory parameters.
        /// </summary>
        /// <param name="taskItem">item in inventory.</param>
        /// <returns></returns>
        private NpgsqlParameter[] CreatePrimInventoryParameters(TaskInventoryItem taskItem)
        {
            List<NpgsqlParameter> parameters =
            [
                _Database.CreateParameter("itemID", taskItem.ItemID),
                _Database.CreateParameter("primID", taskItem.ParentPartID),
                _Database.CreateParameter("assetID", taskItem.AssetID),
                _Database.CreateParameter("parentFolderID", taskItem.ParentID),
                _Database.CreateParameter("invType", taskItem.InvType),
                _Database.CreateParameter("assetType", taskItem.Type),
                _Database.CreateParameter("name", taskItem.Name),
                _Database.CreateParameter("description", taskItem.Description),
                _Database.CreateParameter("creationDate", taskItem.CreationDate),
                _Database.CreateParameter("creatorID", taskItem.CreatorID),
                _Database.CreateParameter("ownerID", taskItem.OwnerID),
                _Database.CreateParameter("lastOwnerID", taskItem.LastOwnerID),
                _Database.CreateParameter("groupID", taskItem.GroupID),
                _Database.CreateParameter("nextPermissions", taskItem.NextPermissions),
                _Database.CreateParameter("currentPermissions", taskItem.CurrentPermissions),
                _Database.CreateParameter("basePermissions", taskItem.BasePermissions),
                _Database.CreateParameter("everyonePermissions", taskItem.EveryonePermissions),
                _Database.CreateParameter("groupPermissions", taskItem.GroupPermissions),
                _Database.CreateParameter("flags", taskItem.Flags),
            ];

            return parameters.ToArray();
        }

        /// <summary>
        /// Creates the region setting parameters.
        /// </summary>
        /// <param name="settings">regionsettings.</param>
        /// <returns></returns>
        private NpgsqlParameter[] CreateRegionSettingParameters(RegionSettings settings)
        {
            List<NpgsqlParameter> parameters =
            [
                _Database.CreateParameter("regionUUID", settings.RegionUUID),
                _Database.CreateParameter("block_terraform", settings.BlockTerraform),
                _Database.CreateParameter("block_fly", settings.BlockFly),
                _Database.CreateParameter("allow_damage", settings.AllowDamage),
                _Database.CreateParameter("restrict_pushing", settings.RestrictPushing),
                _Database.CreateParameter("allow_land_resell", settings.AllowLandResell),
                _Database.CreateParameter("allow_land_join_divide", settings.AllowLandJoinDivide),
                _Database.CreateParameter("block_show_in_search", settings.BlockShowInSearch),
                _Database.CreateParameter("agent_limit", settings.AgentLimit),
                _Database.CreateParameter("object_bonus", settings.ObjectBonus),
                _Database.CreateParameter("maturity", settings.Maturity),
                _Database.CreateParameter("disable_scripts", settings.DisableScripts),
                _Database.CreateParameter("disable_collisions", settings.DisableCollisions),
                _Database.CreateParameter("disable_physics", settings.DisablePhysics),
                _Database.CreateParameter("terrain_texture_1", settings.TerrainTexture1),
                _Database.CreateParameter("terrain_texture_2", settings.TerrainTexture2),
                _Database.CreateParameter("terrain_texture_3", settings.TerrainTexture3),
                _Database.CreateParameter("terrain_texture_4", settings.TerrainTexture4),
                _Database.CreateParameter("elevation_1_nw", settings.Elevation1NW),
                _Database.CreateParameter("elevation_2_nw", settings.Elevation2NW),
                _Database.CreateParameter("elevation_1_ne", settings.Elevation1NE),
                _Database.CreateParameter("elevation_2_ne", settings.Elevation2NE),
                _Database.CreateParameter("elevation_1_se", settings.Elevation1SE),
                _Database.CreateParameter("elevation_2_se", settings.Elevation2SE),
                _Database.CreateParameter("elevation_1_sw", settings.Elevation1SW),
                _Database.CreateParameter("elevation_2_sw", settings.Elevation2SW),
                _Database.CreateParameter("water_height", settings.WaterHeight),
                _Database.CreateParameter("terrain_raise_limit", settings.TerrainRaiseLimit),
                _Database.CreateParameter("terrain_lower_limit", settings.TerrainLowerLimit),
                _Database.CreateParameter("use_estate_sun", settings.UseEstateSun),
                _Database.CreateParameter("Sandbox", settings.Sandbox),
                _Database.CreateParameter("fixed_sun", settings.FixedSun),
                _Database.CreateParameter("sun_position", settings.SunPosition),
                _Database.CreateParameter("sunvectorx", settings.SunVector.X),
                _Database.CreateParameter("sunvectory", settings.SunVector.Y),
                _Database.CreateParameter("sunvectorz", settings.SunVector.Z),
                _Database.CreateParameter("covenant", settings.Covenant),
                _Database.CreateParameter("covenant_datetime", settings.CovenantChangedDateTime),
                _Database.CreateParameter("Loaded_Creation_DateTime", settings.LoadedCreationDateTime),
                _Database.CreateParameter("Loaded_Creation_ID", settings.LoadedCreationID),
                _Database.CreateParameter("map_tile_ID", settings.TerrainImageID),
                _Database.CreateParameter("block_search", settings.GodBlockSearch),
                _Database.CreateParameter("casino", settings.Casino),
                _Database.CreateParameter("ParcelImageID", settings.ParcelImageID),
                _Database.CreateParameter("TelehubObject", settings.TelehubObject),
                _Database.CreateParameter("cacheID", settings.CacheID),
                _Database.CreateParameter("TerrainPBR1", settings.TerrainPBR1),
                _Database.CreateParameter("TerrainPBR2", settings.TerrainPBR2),
                _Database.CreateParameter("TerrainPBR3", settings.TerrainPBR3),
                _Database.CreateParameter("TerrainPBR4", settings.TerrainPBR4),
            ];

            return parameters.ToArray();
        }

        /// <summary>
        /// Creates the land parameters.
        /// </summary>
        /// <param name="land">land parameters.</param>
        /// <param name="regionUUID">region UUID.</param>
        /// <returns></returns>
        private NpgsqlParameter[] CreateLandParameters(LandData land, UUID regionUUID)
        {
            List<NpgsqlParameter> parameters =
            [
                _Database.CreateParameter("UUID", land.GlobalID),
                _Database.CreateParameter("RegionUUID", regionUUID),
                _Database.CreateParameter("LocalLandID", land.LocalID),
                // Bitmap is a byte[512]
                _Database.CreateParameter("Bitmap", land.Bitmap),
                _Database.CreateParameter("Name", land.Name),
                _Database.CreateParameter("Description", land.Description),
                _Database.CreateParameter("OwnerUUID", land.OwnerID),
                _Database.CreateParameter("IsGroupOwned", land.IsGroupOwned),
                _Database.CreateParameter("Area", land.Area),
                _Database.CreateParameter("AuctionID", land.AuctionID), //Unemplemented
                _Database.CreateParameter("Category", (int)land.Category), //Enum libsecondlife.Parcel.ParcelCategory
                _Database.CreateParameter("ClaimDate", land.ClaimDate),
                _Database.CreateParameter("ClaimPrice", land.ClaimPrice),
                _Database.CreateParameter("GroupUUID", land.GroupID),
                _Database.CreateParameter("SalePrice", land.SalePrice),
                _Database.CreateParameter("LandStatus", (int)land.Status), //Enum. libsecondlife.Parcel.ParcelStatus
                _Database.CreateParameter("LandFlags", land.Flags),
                _Database.CreateParameter("LandingType", Convert.ToInt32( land.LandingType) ),
                _Database.CreateParameter("MediaAutoScale", Convert.ToInt32( land.MediaAutoScale )),
                _Database.CreateParameter("MediaTextureUUID", land.MediaID),
                _Database.CreateParameter("MediaURL", land.MediaURL),
                _Database.CreateParameter("MusicURL", land.MusicURL),
                _Database.CreateParameter("PassHours", land.PassHours),
                _Database.CreateParameter("PassPrice", land.PassPrice),
                _Database.CreateParameter("SnapshotUUID", land.SnapshotID),
                _Database.CreateParameter("UserLocationX", land.UserLocation.X),
                _Database.CreateParameter("UserLocationY", land.UserLocation.Y),
                _Database.CreateParameter("UserLocationZ", land.UserLocation.Z),
                _Database.CreateParameter("UserLookAtX", land.UserLookAt.X),
                _Database.CreateParameter("UserLookAtY", land.UserLookAt.Y),
                _Database.CreateParameter("UserLookAtZ", land.UserLookAt.Z),
                _Database.CreateParameter("AuthBuyerID", land.AuthBuyerID),
                _Database.CreateParameter("OtherCleanTime", land.OtherCleanTime),
                _Database.CreateParameter("Dwell", land.Dwell),
                _Database.CreateParameter("MediaDescription", land.MediaDescription),
                _Database.CreateParameter("MediaType", land.MediaType),
                _Database.CreateParameter("MediaWidth", land.MediaWidth),
                _Database.CreateParameter("MediaHeight", land.MediaHeight),
                _Database.CreateParameter("MediaLoop", land.MediaLoop),
                _Database.CreateParameter("ObscureMusic", land.ObscureMusic),
                _Database.CreateParameter("ObscureMedia", land.ObscureMedia),
                _Database.CreateParameter("SeeAVs", land.SeeAVs),
                _Database.CreateParameter("AnyAVSounds", land.AnyAVSounds),
                _Database.CreateParameter("GroupAVSounds", land.GroupAVSounds),
            ];

            if (land.Environment == null)
                parameters.Add(_Database.CreateParameter("environment", ""));
            else
            {
                try
                {
                    parameters.Add(_Database.CreateParameter("environment", ViewerEnvironment.ToOSDString(land.Environment)));
                }
                catch
                {
                    parameters.Add(_Database.CreateParameter("environment", ""));
                }
            }

            return parameters.ToArray();
        }

        /// <summary>
        /// Creates the land access parameters.
        /// </summary>
        /// <param name="parcelAccessEntry">parcel access entry.</param>
        /// <param name="parcelID">parcel ID.</param>
        /// <returns></returns>
        private NpgsqlParameter[] CreateLandAccessParameters(LandAccessEntry parcelAccessEntry, UUID parcelID)
        {
            List<NpgsqlParameter> parameters =
            [
                _Database.CreateParameter("LandUUID", parcelID),
                _Database.CreateParameter("AccessUUID", parcelAccessEntry.AgentID),
                _Database.CreateParameter("Flags", parcelAccessEntry.Flags),
                _Database.CreateParameter("Expires", parcelAccessEntry.Expires),
            ];

            return parameters.ToArray();
        }

        /// <summary>
        /// Creates the prim parameters for storing in DB.
        /// </summary>
        /// <param name="prim">Basic data of SceneObjectpart prim.</param>
        /// <param name="sceneGroupID">The scenegroup ID.</param>
        /// <param name="regionUUID">The region ID.</param>
        /// <returns></returns>
        private NpgsqlParameter[] CreatePrimParameters(SceneObjectPart prim, UUID sceneGroupID, UUID regionUUID)
        {
            List<NpgsqlParameter> parameters =
            [
                _Database.CreateParameter("UUID", prim.UUID),
                _Database.CreateParameter("RegionUUID", regionUUID),
                _Database.CreateParameter("CreationDate", prim.CreationDate),
                _Database.CreateParameter("Name", prim.Name),
                _Database.CreateParameter("SceneGroupID", sceneGroupID),
                // the UUID of the root part for this SceneObjectGroup
                // various text fields
                _Database.CreateParameter("Text", prim.Text),
                _Database.CreateParameter("ColorR", prim.Color.R),
                _Database.CreateParameter("ColorG", prim.Color.G),
                _Database.CreateParameter("ColorB", prim.Color.B),
                _Database.CreateParameter("ColorA", prim.Color.A),
                _Database.CreateParameter("Description", prim.Description),
                _Database.CreateParameter("SitName", prim.SitName),
                _Database.CreateParameter("TouchName", prim.TouchName),
                // permissions
                _Database.CreateParameter("ObjectFlags", (uint)prim.Flags),
                _Database.CreateParameter("CreatorID", prim.CreatorID),
                _Database.CreateParameter("OwnerID", prim.OwnerID),
                _Database.CreateParameter("GroupID", prim.GroupID),
                _Database.CreateParameter("LastOwnerID", prim.LastOwnerID),
                _Database.CreateParameter("RezzerID", prim.RezzerID),
                _Database.CreateParameter("OwnerMask", prim.OwnerMask),
                _Database.CreateParameter("NextOwnerMask", prim.NextOwnerMask),
                _Database.CreateParameter("GroupMask", prim.GroupMask),
                _Database.CreateParameter("EveryoneMask", prim.EveryoneMask),
                _Database.CreateParameter("BaseMask", prim.BaseMask),
                // vectors
                _Database.CreateParameter("PositionX", prim.OffsetPosition.X),
                _Database.CreateParameter("PositionY", prim.OffsetPosition.Y),
                _Database.CreateParameter("PositionZ", prim.OffsetPosition.Z),
                _Database.CreateParameter("GroupPositionX", prim.GroupPosition.X),
                _Database.CreateParameter("GroupPositionY", prim.GroupPosition.Y),
                _Database.CreateParameter("GroupPositionZ", prim.GroupPosition.Z),
                _Database.CreateParameter("VelocityX", prim.Velocity.X),
                _Database.CreateParameter("VelocityY", prim.Velocity.Y),
                _Database.CreateParameter("VelocityZ", prim.Velocity.Z),
                _Database.CreateParameter("AngularVelocityX", prim.AngularVelocity.X),
                _Database.CreateParameter("AngularVelocityY", prim.AngularVelocity.Y),
                _Database.CreateParameter("AngularVelocityZ", prim.AngularVelocity.Z),
                _Database.CreateParameter("AccelerationX", prim.Acceleration.X),
                _Database.CreateParameter("AccelerationY", prim.Acceleration.Y),
                _Database.CreateParameter("AccelerationZ", prim.Acceleration.Z),
                // quaternions
                _Database.CreateParameter("RotationX", prim.RotationOffset.X),
                _Database.CreateParameter("RotationY", prim.RotationOffset.Y),
                _Database.CreateParameter("RotationZ", prim.RotationOffset.Z),
                _Database.CreateParameter("RotationW", prim.RotationOffset.W),
            ];

            // Sit target
            Vector3 sitTargetPos = prim.SitTargetPositionLL;
            parameters.Add(_Database.CreateParameter("SitTargetOffsetX", sitTargetPos.X));
            parameters.Add(_Database.CreateParameter("SitTargetOffsetY", sitTargetPos.Y));
            parameters.Add(_Database.CreateParameter("SitTargetOffsetZ", sitTargetPos.Z));

            Quaternion sitTargetOrient = prim.SitTargetOrientationLL;
            parameters.Add(_Database.CreateParameter("SitTargetOrientW", sitTargetOrient.W));
            parameters.Add(_Database.CreateParameter("SitTargetOrientX", sitTargetOrient.X));
            parameters.Add(_Database.CreateParameter("SitTargetOrientY", sitTargetOrient.Y));
            parameters.Add(_Database.CreateParameter("SitTargetOrientZ", sitTargetOrient.Z));

            Vector3 standTargetPos = prim.StandOffset;
            parameters.Add(_Database.CreateParameter("standtargetx", standTargetPos.X));
            parameters.Add(_Database.CreateParameter("standtargety", standTargetPos.Y));
            parameters.Add(_Database.CreateParameter("standtargetz", standTargetPos.Z));

            parameters.Add(_Database.CreateParameter("sitactrange", prim.SitActiveRange));

            parameters.Add(_Database.CreateParameter("PayPrice", prim.PayPrice[0]));
            parameters.Add(_Database.CreateParameter("PayButton1", prim.PayPrice[1]));
            parameters.Add(_Database.CreateParameter("PayButton2", prim.PayPrice[2]));
            parameters.Add(_Database.CreateParameter("PayButton3", prim.PayPrice[3]));
            parameters.Add(_Database.CreateParameter("PayButton4", prim.PayPrice[4]));

            if ((prim.SoundFlags & 1) != 0) // Looped
            {
                parameters.Add(_Database.CreateParameter("LoopedSound", prim.Sound));
                parameters.Add(_Database.CreateParameter("LoopedSoundGain", prim.SoundGain));
            }
            else
            {
                parameters.Add(_Database.CreateParameter("LoopedSound", UUID.Zero));
                parameters.Add(_Database.CreateParameter("LoopedSoundGain", 0.0f));
            }

            parameters.Add(_Database.CreateParameter("TextureAnimation", prim.TextureAnimation));
            parameters.Add(_Database.CreateParameter("ParticleSystem", prim.ParticleSystem));

            parameters.Add(_Database.CreateParameter("CameraEyeOffsetX", prim.GetCameraEyeOffset().X));
            parameters.Add(_Database.CreateParameter("CameraEyeOffsetY", prim.GetCameraEyeOffset().Y));
            parameters.Add(_Database.CreateParameter("CameraEyeOffsetZ", prim.GetCameraEyeOffset().Z));

            parameters.Add(_Database.CreateParameter("CameraAtOffsetX", prim.GetCameraAtOffset().X));
            parameters.Add(_Database.CreateParameter("CameraAtOffsetY", prim.GetCameraAtOffset().Y));
            parameters.Add(_Database.CreateParameter("CameraAtOffsetZ", prim.GetCameraAtOffset().Z));

            if (prim.GetForceMouselook())
                parameters.Add(_Database.CreateParameter("ForceMouselook", 1));
            else
                parameters.Add(_Database.CreateParameter("ForceMouselook", 0));

            parameters.Add(_Database.CreateParameter("ScriptAccessPin", prim.ScriptAccessPin));

            if (prim.AllowedDrop)
                parameters.Add(_Database.CreateParameter("AllowedDrop", 1));
            else
                parameters.Add(_Database.CreateParameter("AllowedDrop", 0));

            if (prim.DIE_AT_EDGE)
                parameters.Add(_Database.CreateParameter("DieAtEdge", 1));
            else
                parameters.Add(_Database.CreateParameter("DieAtEdge", 0));

            parameters.Add(_Database.CreateParameter("SalePrice", prim.SalePrice));
            parameters.Add(_Database.CreateParameter("SaleType", prim.ObjectSaleType));

            byte clickAction = prim.ClickAction;
            parameters.Add(_Database.CreateParameter("ClickAction", clickAction));

            parameters.Add(_Database.CreateParameter("Material", prim.Material));

            parameters.Add(_Database.CreateParameter("CollisionSound", prim.CollisionSound));
            parameters.Add(_Database.CreateParameter("CollisionSoundVolume", prim.CollisionSoundVolume));

            parameters.Add(_Database.CreateParameter("PassTouches", (bool)prim.PassTouches));
            parameters.Add(_Database.CreateParameter("PassCollisions", (bool)prim.PassCollisions));

            parameters.Add(_Database.CreateParameter("LinkNumber", prim.LinkNum));
            parameters.Add(_Database.CreateParameter("MediaURL", prim.MediaUrl));

            if (prim.VehicleParams != null)
                parameters.Add(_Database.CreateParameter("Vehicle", prim.VehicleParams.ToXml2()));
            else
                parameters.Add(_Database.CreateParameter("Vehicle", string.Empty));

            if (prim.PhysicsInertia != null)
                parameters.Add(_Database.CreateParameter("PhysInertia", prim.PhysicsInertia.ToXml2()));
            else
                parameters.Add(_Database.CreateParameter("PhysInertia", string.Empty));

            if (prim.DynAttrs != null && prim.DynAttrs.CountNamespaces > 0)
                parameters.Add(_Database.CreateParameter("DynAttrs", prim.DynAttrs.ToXml()));
            else
                parameters.Add(_Database.CreateParameter("DynAttrs", null));

            parameters.Add(_Database.CreateParameter("PhysicsShapeType", prim.PhysicsShapeType));
            parameters.Add(_Database.CreateParameter("Density", (double)prim.Density));
            parameters.Add(_Database.CreateParameter("GravityModifier", (double)prim.GravityModifier));
            parameters.Add(_Database.CreateParameter("Friction", (double)prim.Friction));
            parameters.Add(_Database.CreateParameter("Restitution", (double)prim.Restitution));
            parameters.Add(_Database.CreateParameter("RotationAxisLocks", prim.RotationAxisLocks));

            parameters.Add(_Database.CreateParameter("pseudocrc", prim.PseudoCRC));

            if (prim.Animations != null)
                parameters.Add(_Database.CreateParameter("sopanims", prim.SerializeAnimations()));
            else
                parameters.Add(_Database.CreateParameterNullBytea("sopanims"));

            if (prim.IsRoot && prim.ParentGroup.LinksetData is not null)
                parameters.Add(_Database.CreateParameter("lnkstBinData", prim.ParentGroup.LinksetData.ToBin()));
            else
                parameters.Add(_Database.CreateParameterNullBytea("lnkstBinData"));

            if(prim.IsRoot)
                parameters.Add(_Database.CreateParameter("StartStr", prim.ParentGroup.RezStringParameter));
            else
                parameters.Add(_Database.CreateParameter("StartStr", null));

            return parameters.ToArray();
        }

        /// <summary>
        /// Creates the primshape parameters for storing in DB.
        /// </summary>
        /// <param name="prim">Basic data of SceneObjectpart prim.</param>
        /// <param name="sceneGroupID">The scene group ID.</param>
        /// <param name="regionUUID">The region UUID.</param>
        /// <returns></returns>
        private NpgsqlParameter[] CreatePrimShapeParameters(SceneObjectPart prim, UUID sceneGroupID, UUID regionUUID)
        {
            List<NpgsqlParameter> parameters = [];

            PrimitiveBaseShape s = prim.Shape;
            parameters.Add(_Database.CreateParameter("UUID", prim.UUID));
            // shape is an enum
            parameters.Add(_Database.CreateParameter("Shape", 0));
            // vectors
            parameters.Add(_Database.CreateParameter("ScaleX", s.Scale.X));
            parameters.Add(_Database.CreateParameter("ScaleY", s.Scale.Y));
            parameters.Add(_Database.CreateParameter("ScaleZ", s.Scale.Z));
            // paths
            parameters.Add(_Database.CreateParameter("PCode", s.PCode));
            parameters.Add(_Database.CreateParameter("PathBegin", s.PathBegin));
            parameters.Add(_Database.CreateParameter("PathEnd", s.PathEnd));
            parameters.Add(_Database.CreateParameter("PathScaleX", s.PathScaleX));
            parameters.Add(_Database.CreateParameter("PathScaleY", s.PathScaleY));
            parameters.Add(_Database.CreateParameter("PathShearX", s.PathShearX));
            parameters.Add(_Database.CreateParameter("PathShearY", s.PathShearY));
            parameters.Add(_Database.CreateParameter("PathSkew", s.PathSkew));
            parameters.Add(_Database.CreateParameter("PathCurve", s.PathCurve));
            parameters.Add(_Database.CreateParameter("PathRadiusOffset", s.PathRadiusOffset));
            parameters.Add(_Database.CreateParameter("PathRevolutions", s.PathRevolutions));
            parameters.Add(_Database.CreateParameter("PathTaperX", s.PathTaperX));
            parameters.Add(_Database.CreateParameter("PathTaperY", s.PathTaperY));
            parameters.Add(_Database.CreateParameter("PathTwist", s.PathTwist));
            parameters.Add(_Database.CreateParameter("PathTwistBegin", s.PathTwistBegin));
            // profile
            parameters.Add(_Database.CreateParameter("ProfileBegin", s.ProfileBegin));
            parameters.Add(_Database.CreateParameter("ProfileEnd", s.ProfileEnd));
            parameters.Add(_Database.CreateParameter("ProfileCurve", s.ProfileCurve));
            parameters.Add(_Database.CreateParameter("ProfileHollow", s.ProfileHollow));

            if (s.TextureEntry is null)
                parameters.Add(_Database.CreateParameterNullBytea("Texture"));
            else
                parameters.Add(_Database.CreateParameter("Texture", s.TextureEntry));

            if (s.ExtraParams is null)
                parameters.Add(_Database.CreateParameterNullBytea("ExtraParams"));
            else
                parameters.Add(_Database.CreateParameter("ExtraParams", s.ExtraParams));

            parameters.Add(_Database.CreateParameter("State", s.State));

            if (null == s.Media)
            {
                parameters.Add(_Database.CreateParameter("Media", DBNull.Value));
            }
            else
            {
                parameters.Add(_Database.CreateParameter("Media", s.Media.ToXml()));
            }

            byte[] matovrdata = s.RenderMaterialsOvrToRawBin();
            if(matovrdata is null)
                parameters.Add(_Database.CreateParameterNullBytea("MatOvrd"));
            else
                parameters.Add(_Database.CreateParameter("MatOvrd", matovrdata));

            return parameters.ToArray();
        }

        #endregion


        private void LoadSpawnPoints(RegionSettings rs)
        {
            rs.ClearSpawnPoints();

            string query = "SELECT \"Yaw\", \"Pitch\", \"Distance\" FROM \"spawn_points\" WHERE \"RegionUUID\" = :RegionUUID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", rs.RegionUUID));
            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            while (reader.Read())
            {
                SpawnPoint sp = new()
                {
                    Yaw = Convert.ToSingle(reader["Yaw"]),
                    Pitch = Convert.ToSingle(reader["Pitch"]),
                    Distance = Convert.ToSingle(reader["Distance"])
                };
                rs.AddSpawnPoint(sp);
            }
        }

        private void SaveSpawnPoints(RegionSettings rs)
        {
            string query = "DELETE FROM \"spawn_points\" WHERE \"RegionUUID\" = :RegionUUID";

            using (NpgsqlConnection conn = new(m_connectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", rs.RegionUUID));
                conn.Open();
                cmd.ExecuteNonQuery();
            }
            foreach (SpawnPoint p in rs.SpawnPoints())
            {
                query = "INSERT INTO \"spawn_points\" (\"RegionUUID\", \"Yaw\", \"Pitch\", \"Distance\") " +
                        "VALUES (:RegionUUID, :Yaw, :Pitch, :Distance)";

                using NpgsqlConnection conn = new(m_connectionString);
                using NpgsqlCommand cmd = new(query, conn);

                cmd.Parameters.Add(_Database.CreateParameter("RegionUUID", rs.RegionUUID));
                cmd.Parameters.Add(_Database.CreateParameter("Yaw", p.Yaw));
                cmd.Parameters.Add(_Database.CreateParameter("Pitch", p.Pitch));
                cmd.Parameters.Add(_Database.CreateParameter("Distance", p.Distance));
                conn.Open();
                cmd.ExecuteNonQuery();
            }
        }

        public UUID[] GetObjectIDs(UUID regionID)
        {
            return new UUID[0];
        }

        public void SaveExtra(UUID regionID, string name, string value)
        {
            string query = "INSERT INTO \"regionextra\" (\"RegionID\", \"Name\", \"value\") " +
                           "VALUES (:RegionID, :Name, :Value) ON CONFLICT (\"RegionID\", \"Name\") DO UPDATE SET value = :Value";

            using NpgsqlConnection connection = new(m_connectionString);

            connection.Open();

            using NpgsqlCommand command = new(query, connection, connection.BeginTransaction());
            try
            {
                command.Parameters.AddWithValue("RegionID", regionID.ToString());
                command.Parameters.AddWithValue("Name", name);
                command.Parameters.AddWithValue("Value", value);
                command.ExecuteNonQuery();
                command.Transaction.Commit();
            }
            catch (Exception e)
            {
                m_Log.ErrorFormat("[REGION DB]: Extra Settings save failed: {0}", e.Message);
                throw;
            }
        }

        public void RemoveExtra(UUID regionID, string name)
        {
            string query = "DELETE FROM \"regionextra\" WHERE \"RegionID\" = :RegionID AND \"Name\" = :Name";

            using NpgsqlConnection connection = new(m_connectionString);
            connection.Open();
            using NpgsqlCommand command = new(query, connection, connection.BeginTransaction());
            try
            {
                command.Parameters.AddWithValue("RegionID", regionID.ToString());
                command.Parameters.AddWithValue("Name", name);
                command.ExecuteNonQuery();
                command.Transaction.Commit();
            }
            catch (Exception e)
            {
                Console.WriteLine(e);
                command.Transaction.Rollback();
            }
        }

        public Dictionary<string, string> GetExtra(UUID regionID)
        {
            string query = "SELECT * FROM \"regionextra\" WHERE \"RegionID\" = :RegionID";

            using NpgsqlConnection conn = new(m_connectionString);
            using NpgsqlCommand cmd = new(query, conn);

            cmd.Parameters.Add(_Database.CreateParameter("RegionID", regionID.ToString()));
            conn.Open();

            using NpgsqlDataReader reader = cmd.ExecuteReader();

            Dictionary<string, string> extraSettings = [];
            while (reader.Read())
            {
                extraSettings.Add(reader["Name"].ToString(), reader["value"].ToString());
            }
            return extraSettings;
        }
    }
}
