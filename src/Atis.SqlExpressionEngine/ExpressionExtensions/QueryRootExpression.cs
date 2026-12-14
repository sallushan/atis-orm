using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;

namespace Atis.SqlExpressionEngine.ExpressionExtensions
{
    public sealed class QueryRootExpression : Expression
    {
        public QueryRootExpression(Type entityType, bool isFiltered = false)
        {
            EntityType = entityType ?? throw new ArgumentNullException(nameof(entityType));
            Type = typeof(IQueryable<>).MakeGenericType(EntityType);
            IsFiltered = isFiltered;
        }

        public Type EntityType { get; }

        /// <summary>
        ///     Set by a preprocessor that has already attached its conditions (global filters) to this root, so that
        ///     the next pass over the tree does not attach them again. Code that builds a root can also set it from the
        ///     start, to read a table without any filter (the ORM does this for the select that reads back a row it has
        ///     just written). The engine itself ignores it: a filtered root and a plain one become the same table.
        /// </summary>
        public bool IsFiltered { get; }

        /// <summary>The same root, marked as having had its conditions attached.</summary>
        public QueryRootExpression AsFiltered() => this.IsFiltered ? this : new QueryRootExpression(this.EntityType, isFiltered: true);

        /// <inheritdoc />
        public override ExpressionType NodeType => ExpressionType.Extension;

        /// <inheritdoc />
        public override Type Type { get; }

        /// <inheritdoc />
        public override bool CanReduce => false;

        protected override Expression VisitChildren(ExpressionVisitor visitor)
        {
            return this;
        }
    }
}
