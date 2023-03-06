using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Neo.Library.Data
{
    internal class DBConnectionInfo
    {   
        private string _connectionString = "";
        private const string _reForConnectionString = "";

        public string ConnectionString { 
            get { return this._connectionString; } 
            set { this._connectionString = value; } 
        }

        public DBConnectionInfo(string connectionString)
        {
            ConnectionString = connectionString;
        }
    }
}
