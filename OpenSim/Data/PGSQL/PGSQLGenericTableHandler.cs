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
using OpenSim.Framework;
using OpenSim.Region.Framework.Interfaces;
using System;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenSim.Data.PGSQL
{
    public class PGSQLGenericTableHandler<T> : PGSqlFramework where T : class, new()
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        protected string m_ConnectionString;
        protected PGSQLManager m_database; //used for parameter type translation
        protected Dictionary<string, FieldInfo> m_Fields =
                new Dictionary<string, FieldInfo>(StringComparer.OrdinalIgnoreCase);

        protected Dictionary<string, string> m_FieldTypes = [];

        protected List<string> m_ColumnNames = null;
        protected string m_Realm;
        protected FieldInfo m_DataField = null;

        protected virtual Assembly Assembly
        {
            get { return GetType().Assembly; }
        }

        public PGSQLGenericTableHandler(string connectionString,
                string realm, string storeName)
            : base(connectionString)
        {
            if (!Regex.IsMatch(realm, @"^\w+$"))
                throw new ArgumentException($"Invalid table name: {realm}");

            m_Realm = realm;

            m_ConnectionString = connectionString;

            if (storeName != string.Empty)
            {
                using (NpgsqlConnection conn = new(m_ConnectionString))
                {
                    conn.Open();
                    Migration m = new(conn, GetType().Assembly, storeName);
                    m.Update();
                }

            }
            m_database = new PGSQLManager(m_ConnectionString);

            Type t = typeof(T);
            FieldInfo[] fields = t.GetFields(BindingFlags.Public |
                                             BindingFlags.Instance |
                                             BindingFlags.DeclaredOnly);

            LoadFieldTypes();

            if (fields.Length == 0)
                return;

            foreach (FieldInfo f in fields)
            {
                if (f.Name != "Data")
                    m_Fields[f.Name] = f;
                else
                    m_DataField = f;
            }

        }

        private void LoadFieldTypes()
        {
            m_FieldTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            string query = string.Format(@"select column_name,data_type
                        from INFORMATION_SCHEMA.COLUMNS
                       where table_name = lower('{0}');

                ", m_Realm);
            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                conn.Open();
                using (NpgsqlDataReader rdr = cmd.ExecuteReader())
                {
                    while (rdr.Read())
                    {
                        // query produces 0 to many rows of single column, so always add the first item in each row
                        m_FieldTypes.Add((string)rdr[0], (string)rdr[1]);
                    }
                }
            }
        }

        private void CheckColumnNames(NpgsqlDataReader reader)
        {
            if (m_ColumnNames != null)
                return;

            m_ColumnNames = new List<string>();

            DataTable schemaTable = reader.GetSchemaTable();

            foreach (DataRow row in schemaTable.Rows)
            {
                if (row["ColumnName"] == null)
                    continue;

                string col = row["ColumnName"].ToString();

                if (!m_Fields.ContainsKey(col))
                    m_ColumnNames.Add(col);
            }
        }

        // TODO GET CONSTRAINTS FROM POSTGRESQL
        private List<string> GetConstraints()
        {
            List<string> constraints = [];
            string query = string.Format(@"select
                    a.attname as column_name
                from
                    pg_class t,
                    pg_class i,
                    pg_index ix,
                    pg_attribute a
                where
                    t.oid = ix.indrelid
                    and i.oid = ix.indexrelid
                    and a.attrelid = t.oid
                    and a.attnum = ANY(ix.indkey)
                    and t.relkind = 'r'
                    and ix.indisunique = true
                    and t.relname = lower('{0}')
            ;", m_Realm);

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new(query, conn))
            {
                conn.Open();
                using (NpgsqlDataReader rdr = cmd.ExecuteReader())
                {
                    while (rdr.Read())
                    {
                        // query produces 0 to many rows of single column, so always add the first item in each row
                        constraints.Add((string)rdr[0]);
                    }
                }
                return constraints;
            }
        }

        public virtual T[] Get(string field, string key)
        {
            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new())
            {
                if ( m_FieldTypes.TryGetValue(field, out string ftype) )
                    cmd.Parameters.Add(m_database.CreateParameter(field, key, ftype));
                else
                    cmd.Parameters.Add(m_database.CreateParameter(field, key));

                string query = $"SELECT * FROM {m_Realm} WHERE {QuoteColumn(field)} = :{field}";

                cmd.Connection = conn;
                cmd.CommandText = query;
                conn.Open();
                return DoQuery(cmd);
            }
        }

        public virtual T[] Get(string field, string[] keys)
        {
            int flen = keys.Length;
            if(flen == 0)
                return new T[0];

            m_FieldTypes.TryGetValue(field, out string ftype);
            List<string> names = [];

            using NpgsqlConnection conn = new(m_ConnectionString);
            using NpgsqlCommand cmd = new();

            for (int i = 0; i < flen; i++)
            {
                string p = "k" + i;
                names.Add(":" + p);
                if (ftype != null)
                    cmd.Parameters.Add(m_database.CreateParameter(p, keys[i], ftype));
                else
                    cmd.Parameters.Add(m_database.CreateParameter(p, keys[i]));
            }

            cmd.Connection = conn;
            cmd.CommandText = $"SELECT * FROM {m_Realm} WHERE {QuoteColumn(field)} IN ({string.Join(", ", names)})";
            conn.Open();

            return DoQuery(cmd);
        }

        public virtual T[] Get(string[] fields, string[] keys)
        {
            if (fields.Length != keys.Length)
                return new T[0];

            List<string> terms = [];

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new())
            {

                for (int i = 0; i < fields.Length; i++)
                {
                    if ( m_FieldTypes.TryGetValue(fields[i], out string ftype) )
                        cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i], ftype));
                    else
                        cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i]));

                    terms.Add(" " + QuoteColumn(fields[i]) + " = :" + fields[i]);
                }

                string where = string.Join(" AND ", terms.ToArray());

                string query = $"SELECT * FROM {m_Realm} WHERE {where}";

                cmd.Connection = conn;
                cmd.CommandText = query;
                conn.Open();
                return DoQuery(cmd);
            }
        }

        protected T[] DoQuery(NpgsqlCommand cmd)
        {
            List<T> result = [];

            cmd.Connection ??= new NpgsqlConnection(m_ConnectionString);

            if (cmd.Connection.State == ConnectionState.Closed)
                cmd.Connection.Open();
            
            using (NpgsqlDataReader reader = cmd.ExecuteReader())
            {
                if (reader == null)
                    return new T[0];

                CheckColumnNames(reader);

                while (reader.Read())
                {
                    T row = new T();

                    foreach (string name in m_Fields.Keys)
                    {
                        if (m_Fields[name].GetValue(row) is bool)
                        {
                            int v = Convert.ToInt32(reader[name]);
                            m_Fields[name].SetValue(row, v != 0 ? true : false);
                        }
                        else if (m_Fields[name].GetValue(row) is UUID)
                        {
                            UUID.TryParse(reader[name].ToString(), out UUID uuid);
                            m_Fields[name].SetValue(row, uuid);
                        }
                        else if (m_Fields[name].GetValue(row) is int)
                        {
                            int v = Convert.ToInt32(reader[name]);
                            m_Fields[name].SetValue(row, v);
                        }
                        else
                        {
                            m_Fields[name].SetValue(row, reader[name]);
                        }
                    }

                    if (m_DataField != null)
                    {
                        Dictionary<string, string> data = [];

                        foreach (string col in m_ColumnNames)
                        {
                            data[col] = reader[col].ToString();

                            if (data[col] == null)
                                data[col] = string.Empty;
                        }

                        m_DataField.SetValue(row, data);
                    }

                    result.Add(row);
                }
                return result.ToArray();
            }
        }

        public virtual T[] Get(string search)
        {
            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new())
            {
                string whereClause = string.IsNullOrEmpty(search) ? "1=1" : "\"ShowInList\" = 1 AND lower(\"Name\") LIKE @pattern";

                cmd.Connection = conn;
                cmd.CommandText = $"SELECT * FROM {m_Realm} WHERE {whereClause}";

                if (!string.IsNullOrEmpty(search))
                {
                    NpgsqlParameter pattern = cmd.Parameters.Add("@pattern", NpgsqlDbType.Varchar);
                    pattern.Value = "%" + search.ToLower().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                }

                //m_log.WarnFormat("[PGSQLGenericTable]: SELECT {0} WHERE {1}", m_Realm, where);

                conn.Open();
                return DoQuery(cmd);
            }
        }

        public virtual bool Store(T row)
        {
            List<string> constraintFields = GetConstraints();
            List<KeyValuePair<string, string>> constraints = [];

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new())
            {

                StringBuilder query = new();
                List<String> names = [];
                List<String> values = [];

                foreach (FieldInfo fi in m_Fields.Values)
                {
                    names.Add(fi.Name);
                    values.Add(":" + fi.Name);
                    // Temporarily return more information about what field is unexpectedly null for
                    // http://opensimulator.org/mantis/view.php?id=5403.  This might be due to a bug in the
                    // InventoryTransferModule or we may be required to substitute a DBNull here.
                    if (fi.GetValue(row) == null)
                        throw new NullReferenceException($"[PGSQL GENERIC TABLE HANDLER]: Trying to store field {fi.Name} for {row} which is unexpectedly null");

                    if (constraintFields.Count > 0 && constraintFields.Contains(fi.Name))
                    {
                        constraints.Add(new KeyValuePair<string, string>(fi.Name, fi.GetValue(row).ToString() ));
                    }

                    if (m_FieldTypes.TryGetValue(fi.Name, out string ftype))
                        cmd.Parameters.Add(m_database.CreateParameter(fi.Name, fi.GetValue(row), ftype));
                    else
                        cmd.Parameters.Add(m_database.CreateParameter(fi.Name, fi.GetValue(row)));
                }

                if (m_DataField != null)
                {
                    Dictionary<string, string> data = (Dictionary<string, string>)m_DataField.GetValue(row);

                    foreach (KeyValuePair<string, string> kvp in data)
                    {
                        if (constraintFields.Count > 0 && constraintFields.Contains(kvp.Key))
                        {
                            constraints.Add(new KeyValuePair<string, string>(kvp.Key, kvp.Key));
                        }
                        names.Add(kvp.Key);
                        values.Add(":" + kvp.Key);

                        if (m_FieldTypes.TryGetValue(kvp.Key, out string ftype))
                            cmd.Parameters.Add(m_database.CreateParameter("" + kvp.Key, kvp.Value, ftype));
                        else
                            cmd.Parameters.Add(m_database.CreateParameter("" + kvp.Key, kvp.Value));
                    }
                }

                query.AppendFormat("UPDATE {0} SET ", m_Realm);
                int i = 0;
                for (i = 0; i < names.Count - 1; i++)
                {
                    query.AppendFormat("\"{0}\" = {1}, ", names[i], values[i]);
                }
                query.AppendFormat("\"{0}\" = {1} ", names[i], values[i]);
                if (constraints.Count > 0)
                {
                    List<string> terms = [];
                    for (int j = 0; j < constraints.Count; j++)
                    {
                        terms.Add(string.Format(" \"{0}\" = :{0}", constraints[j].Key));
                    }
                    string where = string.Join(" AND ", terms.ToArray());
                    query.AppendFormat(" WHERE {0} ", where);

                }
                cmd.Connection = conn;
                cmd.CommandText = query.ToString();

                conn.Open();
                if (constraints.Count > 0 && cmd.ExecuteNonQuery() > 0)
                {
                    //m_log.WarnFormat("[PGSQLGenericTable]: Updating {0}", m_Realm);
                    return true;
                }
                else
                {
                    // assume record has not yet been inserted

                    query = new StringBuilder();
                    query.AppendFormat("INSERT INTO {0} (\"", m_Realm);
                    query.Append(string.Join("\",\"", names.ToArray()));
                    query.Append("\") values (" + string.Join(",", values.ToArray()) + ")");
                    cmd.Connection = conn;
                    cmd.CommandText = query.ToString();

                    // m_log.WarnFormat("[PGSQLGenericTable]: Inserting into {0} sql {1}", m_Realm, cmd.CommandText);

                    if (conn.State != ConnectionState.Open)
                        conn.Open();
                    if (cmd.ExecuteNonQuery() > 0)
                        return true;
                }

                return false;
            }
        }

        public virtual bool Delete(string field, string key)
        {
            return Delete(new string[] { field }, new string[] { key });
        }

        public virtual bool Delete(string[] fields, string[] keys)
        {
            if (fields.Length != keys.Length)
                return false;

            List<string> terms = [];

            using (NpgsqlConnection conn = new(m_ConnectionString))
            using (NpgsqlCommand cmd = new())
            {
                for (int i = 0; i < fields.Length; i++)
                {
                    if (m_FieldTypes.TryGetValue(fields[i], out string ftype))
                        cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i], ftype));
                    else
                        cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i]));

                    terms.Add(" " + QuoteColumn(fields[i]) + " = :" + fields[i]);
                }

                string where = string.Join(" AND ", terms.ToArray());

                string query = string.Format("DELETE FROM {0} WHERE {1}", m_Realm, where);

                cmd.Connection = conn;
                cmd.CommandText = query;
                conn.Open();

                if (cmd.ExecuteNonQuery() > 0)
                {
                    //m_log.Warn("[PGSQLGenericTable]: " + deleteCommand);
                    return true;
                }
                return false;
            }
        }
        public long GetCount(string field, string key)
        {
            return GetCount(new string[] { field }, new string[] { key });
        }

        public long GetCount(string[] fields, string[] keys)
        {
            if (fields.Length != keys.Length)
                return 0;

            List<string> terms = [];

            using (NpgsqlCommand cmd = new())
            {
                for (int i = 0; i < fields.Length; i++)
                {
                    if (m_FieldTypes.TryGetValue(fields[i], out string ftype))
                        cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i], ftype));
                    else
                        cmd.Parameters.Add(m_database.CreateParameter(fields[i], keys[i]));
                    terms.Add(QuoteColumn(fields[i]) + " = :" + fields[i]);
                }

                string where = string.Join(" and ", terms.ToArray());

                string query = $"SELECT COUNT(*) FROM {m_Realm} WHERE {where}";

                cmd.CommandText = query;

                Object result = DoQueryScalar(cmd);

                return Convert.ToInt64(result);
            }
        }

        public long GetCount(string where)
        {
            using (NpgsqlCommand cmd = new())
            {
                string query = $"SELECT COUNT(*) FROM {m_Realm} WHERE {where}";

                cmd.CommandText = query;

                object result = DoQueryScalar(cmd);

                return Convert.ToInt64(result);
            }
        }

        public object DoQueryScalar(NpgsqlCommand cmd)
        {
            using (NpgsqlConnection dbcon = new(m_ConnectionString))
            {
                dbcon.Open();
                cmd.Connection = dbcon;

                return cmd.ExecuteScalar();
            }
        }

        private string QuoteColumn(string field)
        {
            if (!m_FieldTypes.ContainsKey(field))
                throw new ArgumentException($"Unknown column: {field}");
            return "\"" + field.Replace("\"", "\"\"") + "\"";
        }
    }
}
