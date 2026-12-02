using Atzonix.DependencyInjection;
using Atis.Expressions;
using Atis.Orm;
using Atis.Orm.SqlServer;
using Atis.SqlExpressionEngine.UnitTest.Converters;
using Atis.SqlExpressionEngine.UnitTest.Preprocessors;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using Atis.Orm.DataAccess;
namespace Atis.SqlExpressionEngine.UnitTest
{
    public static class UnitTestDataContextConfigurationExtensions
    {
        public static DataContextConfiguration UseUnitTestCustomization(this DataContextConfiguration config)
        {
            config.AddOrUpdateExtension(new UnitTestCustomizationContextExtension());
            // Every executed SQL command is written to the test output. A test that calls UseLogging
            // itself afterwards replaces this.
            config.UseLogging(ConsoleCommandLoggerFactory.Instance);
            return config;
        }
    }

    public class UnitTestCustomizationContextExtension : IServiceContextExtension
    {
        public void AddServices(IServiceCollection services)
        {
            var builder = new OrmServiceBuilder(services);
            builder.AddConverterFactory<SqlFunctionConverterFactory>();
        }
    }
}
