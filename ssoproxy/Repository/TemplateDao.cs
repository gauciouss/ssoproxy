using Microsoft.Data.SqlClient;

namespace ssoproxy.Repository
{
    public abstract class TemplateDao<T> where T : class
    {
        protected readonly string ConnectionString;
        protected readonly ILogger<TemplateDao<T>> Logger;

        public TemplateDao(IConfiguration configuration, ILogger<TemplateDao<T>> logger)
        {
            ConnectionString = configuration.GetConnectionString("MSSQL")
                ?? throw new InvalidOperationException("Missing MSSQL connection string.");
            Logger = logger;
        }

        protected abstract SqlConnection CreateConnection(string connectionString);
    }
}
