using Atis.Orm.Translation;
using Atis.SqlExpressionEngine.Internal;
using Atis.SqlExpressionEngine.Services;
using Atis.SqlExpressionEngine.SqlExpressions;
using System.Text;

namespace Atis.SqlExpressionEngine.UnitTest
{
    public class SqlExpressionTranslator
    {
        private Dictionary<Guid, string> aliasCache = new Dictionary<Guid, string>();
        private Dictionary<Guid, int> expressionIdCache = new Dictionary<Guid, int>();

        private string GetSimpleAlias(Guid aliasGuid, string prefix = null)
        {
            if (!this.aliasCache.TryGetValue(aliasGuid, out var alias))
            {
                alias = $"{(prefix ?? "a")}_{this.aliasCache.Count + 1}";
                this.aliasCache.Add(aliasGuid, alias);
            }
            return alias;
        }

        public string Translate(SqlExpression sqlExpression)
        {
            if (sqlExpression is SqlDerivedTableExpression sqlDerivedTableExpression)
            {
                return this.TranslateSqlDerivedTableExpression(sqlDerivedTableExpression);
            }
            //else if (sqlExpression is SqlAliasedJoinSourceExpression sqlAliasedJoinSourceExpression)
            //{
            //    return this.TranslateSqlAliasedJoinSourceExpression(sqlAliasedJoinSourceExpression);
            //}
            else if (sqlExpression is SqlAliasedFromSourceExpression sqlAliasedFromSourceExpression)
            {
                return this.TranslateSqlAliasedFromSourceExpression(sqlAliasedFromSourceExpression);
            }
            else if (sqlExpression is SqlBinaryExpression sqlBinaryExpression)
            {
                return this.TranslateSqlBinaryExpression(sqlBinaryExpression);
            }
            else if (sqlExpression is SqlLiteralExpression sqlLiteralExpression)
            {
                return this.TranslateSqlLiteralExpression(sqlLiteralExpression);
            }
            else if (sqlExpression is SqlCollectionExpression sqlCollectionExpression)
            {
                return this.TranslateSqlCollectionExpression(sqlCollectionExpression);
            }
            else if (sqlExpression is SqlExistsExpression sqlExistsExpression)
            {
                return this.TranslateSqlExistsExpression(sqlExistsExpression);
            }
            else if (sqlExpression is SqlDataSourceColumnExpression sqlDataSourceColumnExpression)
            {
                return this.TranslateSqlDataSourceColumnExpression(sqlDataSourceColumnExpression);
            }
            else if (sqlExpression is Atis.Orm.Functions.SqlTemplateFunctionExpression templateFunction)
            {
                return this.TranslateTemplateFunction(templateFunction);
            }
            else if (sqlExpression is Atis.Orm.Functions.SqlWindowFunctionExpression windowFunction)
            {
                return this.TranslateWindowFunction(windowFunction);
            }
            else if (sqlExpression is Atis.Orm.Functions.SqlOverClauseExpression overClause)
            {
                return this.TranslateOverClause(overClause);
            }
            else if (sqlExpression is SqlAggregateFunctionExpression aggregateFunction)
            {
                return this.TranslateAggregateFunction(aggregateFunction);
            }
            else if (sqlExpression is SqlFunctionExpression sqlFunctionExpression)
            {
                return this.TranslateSqlFunctionExpression(sqlFunctionExpression);
            }
            else if (sqlExpression is SqlParameterExpression sqlParameterExpression)
            {
                return this.TranslateSqlParameterExpression(sqlParameterExpression);
            }
            else if (sqlExpression is SqlTableExpression sqlTableExpression)
            {
                return this.TranslateSqlTableExpression(sqlTableExpression);
            }
            else if (sqlExpression is SqlAliasExpression sqlAliasExpression)
            {
                return this.TranslateSqlAliasExpression(sqlAliasExpression);
            }
            else if (sqlExpression is SqlCteReferenceExpression sqlCteExpression)
            {
                return this.TranslateSqlCteReferenceExpression(sqlCteExpression);
            }
            else if (sqlExpression is SqlConditionalExpression sqlConditionExpression)
            {
                return this.TranslateSqlConditionalExpression(sqlConditionExpression);
            }
            else if (sqlExpression is SqlUpdateExpression sqlUpdateExpression)
            {
                return this.TranslateSqlUpdateExpression(sqlUpdateExpression);
            }
            else if (sqlExpression is SqlInsertExpression sqlInsertExpression)
            {
                return this.TranslateSqlInsertExpression(sqlInsertExpression);
            }
            else if (sqlExpression is SqlOutputColumnExpression sqlOutputColumnExpression)
            {
                return this.TranslateSqlOutputColumnExpression(sqlOutputColumnExpression);
            }
            else if (sqlExpression is SqlDeleteExpression sqlDeleteExpression)
            {
                return this.TranslateSqlDeleteExpression(sqlDeleteExpression);
            }
            else if (sqlExpression is SqlNotExpression sqlNotExpression)
            {
                return this.TranslateSqlNotExpression(sqlNotExpression);
            }
            else if (sqlExpression is SqlInValuesExpression sqlInValuesExpression)
            {
                return this.TranslateSqlInValuesExpression(sqlInValuesExpression);
            }
            else if (sqlExpression is SqlDelimitedValuesExpression sqlDelimitedValuesExpression)
            {
                return this.TranslateSqlDelimitedValuesExpression(sqlDelimitedValuesExpression);
            }
            else if (sqlExpression is SqlOptionalPredicateExpression sqlOptionalPredicateExpression)
            {
                return this.TranslateSqlOptionalPredicateExpression(sqlOptionalPredicateExpression);
            }
            else if (sqlExpression is SqlLikeAnyExpression sqlLikeAnyExpression)
            {
                return this.TranslateSqlLikeAnyExpression(sqlLikeAnyExpression);
            }
            //else if (sqlExpression is SqlKeywordExpression sqlKeywordExpression)
            //{
            //    return this.TranslateSqlKeywordExpression(sqlKeywordExpression);
            //}
            else if (sqlExpression is SqlNegateExpression sqlNegateExpression)
            {
                return this.TranslateSqlNegateExpression(sqlNegateExpression);
            }
            else if (sqlExpression is SqlCastExpression sqlCastExpression)
            {
                return this.TranslateSqlCastExpression(sqlCastExpression);
            }
            else if (sqlExpression is SqlNewDateTimeExpression sqlNewDateTime)
            {
                return $"newDateTime({string.Join(", ", new[] { sqlNewDateTime.Year, sqlNewDateTime.Month, sqlNewDateTime.Day, sqlNewDateTime.Hour, sqlNewDateTime.Minute, sqlNewDateTime.Second, sqlNewDateTime.Millisecond }.Where(x => x != null).Select(x => this.Translate(x)))})";
            }
            else if (sqlExpression is SqlDateAddExpression sqlDateAddExpression)
            {
                return this.TranslateSqlDateAddExpression(sqlDateAddExpression);
            }
            else if (sqlExpression is SqlDatePartExpression sqlDatePartExpression)
            {
                return this.TranslateSqlDatePartExpression(sqlDatePartExpression);
            }
            else if (sqlExpression is SqlDateSubtractExpression sqlDateSubtractExpression)
            {
                return this.TranslateSqlSubtractExpression(sqlDateSubtractExpression);
            }
            else if (sqlExpression is SqlStringFunctionExpression sqlStringFunction)
            {
                return this.TranslateSqlStringFunctionExpression(sqlStringFunction);
            }
            else if (sqlExpression is SqlLikeExpression sqlLikeExpression)
            {
                return this.TranslateSqlLikeExpression(sqlLikeExpression);
            }
            else if (sqlExpression is SqlUnionQueryExpression sqlUnionQueryExpression)
            {
                return this.TranslateSqlUnionQueryExpression(sqlUnionQueryExpression);
            }
            else if (sqlExpression is SqlStandaloneSelectExpression sqlStandaloneSelectExpression)
            {
                return this.TranslateSqlStandaloneSelectExpression(sqlStandaloneSelectExpression);
            }
            else if (sqlExpression is SqlQueryableExpression sqlQueryableExpression)
            {
                return this.TranslateSqlQueryableExpression(sqlQueryableExpression);
            }
            else if (sqlExpression is SqlFragmentExpression sqlFragment)
            {
                return sqlFragment.Fragment;
            }
            else if (sqlExpression is SqlInsertIntoExpression sqlInsertInto)
            {
                return this.TranslateSqlInsertIntoExpression(sqlInsertInto);
            }
            else if (sqlExpression is SqlNewGuidExpression sqlNewGuid)
            {
                return this.TranslateSqlNewGuidExpression(sqlNewGuid);
            }
            else
            {
                throw new NotSupportedException($"SqlExpression type '{sqlExpression?.GetType().Name}' is not supported.");
            }
        }

        private string TranslateSqlNewGuidExpression(SqlNewGuidExpression sqlNewGuid)
        {
            return "newId()";
        }

        private string TranslateSqlInsertIntoExpression(SqlInsertIntoExpression sqlInsertInto)
        {
            var query = new StringBuilder();
            var selectColumns = sqlInsertInto.SelectQuery.SelectColumnCollection.SelectColumns.ToList();
            var propertyWithDbColumnMap = (
                                          from tableCol in sqlInsertInto.TableColumns
                                          join selectCol in selectColumns on tableCol.ModelPropertyName equals selectCol.Alias
                                          select new { selectCol.Alias, tableCol.DatabaseColumnName }
                                          )
                                          .ToDictionary(x => x.Alias, x => x.DatabaseColumnName);
            var selectColumnsNotFoundInMap = selectColumns.Where(x => !propertyWithDbColumnMap.ContainsKey(x.Alias)).ToList();
            if (selectColumnsNotFoundInMap.Count > 0)
                throw new InvalidOperationException($"Some columns in Select List in {nameof(sqlInsertInto)} derived table are not found in the table '{sqlInsertInto.SqlTable.TableName}': {string.Join(", ", selectColumnsNotFoundInMap.Select(x => x.Alias))}");
            query.Append($"insert into {SqlTableNaming.GetQualifiedName(sqlInsertInto.SqlTable)}(");
            query.Append(string.Join(", ", selectColumns.Select(x => propertyWithDbColumnMap[x.Alias])));
            query.Append(')');
            query.AppendLine();
            query.Append(this.Translate(sqlInsertInto.SelectQuery));
            return query.ToString();
        }

        private string TranslateSqlInsertExpression(SqlInsertExpression sqlInsert)
        {
            var tableName = SqlTableNaming.GetQualifiedName(sqlInsert.Table);
            var query = new StringBuilder();
            query.Append($"insert into {tableName} ({string.Join(", ", sqlInsert.Columns)})\r\n");
            if (sqlInsert.Outputs.Count > 0)
            {
                query.Append("output ");
                query.Append(string.Join(", ", sqlInsert.Outputs.Select(x => $"{this.Translate(x.ColumnExpression)} as {x.Alias}")));
                query.Append("\r\n");
            }
            query.Append($"values ({string.Join(", ", sqlInsert.Values.Select(this.Translate))})");
            return query.ToString();
        }

        private string TranslateSqlQueryableExpression(SqlQueryableExpression sqlQueryableExpression)
        {
            return $"Queryable: {{\r\n{Indent(this.Translate(sqlQueryableExpression.Query))}\r\n}}";
        }

        private string TranslateSqlCollectionExpression(SqlCollectionExpression sqlCollectionExpression)
        {
            return string.Join(", ", sqlCollectionExpression.SqlExpressions.Select(this.Translate));
        }

        private string TranslateSqlStandaloneSelectExpression(SqlStandaloneSelectExpression node)
        {
            return $"(select {this.TranslateSelectColumns(node.SelectList)})";
        }

        private string TranslateSqlAliasedFromSourceExpression(SqlAliasedFromSourceExpression node)
        {
            return $"{this.Translate(node.QuerySource)} as {this.GetSimpleAlias(node.Alias)}";
        }

        private string TranslateSqlAliasedJoinSourceExpression(SqlDerivedTableExpression parentTable, SqlAliasedJoinSourceExpression node)
        {
            var alias = this.GetSimpleAlias(node.Alias, node.JoinName);
            var joinCondition = node.JoinCondition != null ? $" on {this.TranslateLogicalExpression(node.JoinCondition)}" : string.Empty;
            return $"{GetSqlJoinType(node.JoinType)} {this.Translate(node.QuerySource)} as {alias}{joinCondition}";
        }

        private static string GetSqlJoinType(SqlJoinType joinType)
        {
            switch (joinType)
            {
                case SqlJoinType.Inner:
                    return "inner join";
                case SqlJoinType.Left:
                    return "left join";
                case SqlJoinType.Right:
                    return "right join";
                case SqlJoinType.Cross:
                    return "cross join";
                case SqlJoinType.OuterApply:
                    return "outer apply";
                case SqlJoinType.CrossApply:
                    return "cross apply";
                case SqlJoinType.FullOuter:
                    return "full outer join";
                default:
                    return joinType.ToString();
            }
        }

        private string ConvertUnionItemToString(UnionItem unionItem, bool prependUnionKeyword)
        {
            string unionKeyword;
            if (prependUnionKeyword)
            {
                if (unionItem.UnionType == SqlUnionType.UnionAll)
                    unionKeyword = "\tunion all\r\n";
                else
                    unionKeyword = "\tunion\r\n";
            }
            else
                unionKeyword = string.Empty;
            var derivedTable = this.Translate(unionItem.DerivedTable);
            if (derivedTable.StartsWith("("))
                derivedTable = derivedTable.Substring(1, derivedTable.Length - 2).Trim();
            return $"{unionKeyword}\t{derivedTable}";
        }

        private string TranslateSqlUnionQueryExpression(SqlUnionQueryExpression node)
        {
            var unions = node.Unions.Select((x, i) => this.ConvertUnionItemToString(x, i > 0));
            return $"(\r\n{string.Join("\r\n", unions)}\r\n)";
        }

        private string Indent(string value, string indentText = "\r\n\t")
        {
            return value.Replace("\r\n", indentText);
        }

        private string JoinInNewLine(SqlDerivedTableExpression parentTable, IEnumerable<SqlAliasedJoinSourceExpression> joins, string separator = "\r\n\t\t")
        {
            var result = string.Join("\r\n\t\t", joins.Select(x => Indent(this.TranslateSqlAliasedJoinSourceExpression(parentTable, x), "\r\n\t\t")));
            if (result.Length > 0)
                result = $"{separator}{result}";
            return result;
        }

        private string JoinPredicate(SqlFilterClauseExpression filterClause, string method)
        {
            if (filterClause is null || filterClause.FilterConditions.Count == 0)
                return string.Empty;

            var predicateString = new StringBuilder();

            for (var i = 0; i < filterClause.FilterConditions.Count; i++)
            {
                var isLastCondition = i == filterClause.FilterConditions.Count - 1;
                var condition = filterClause.FilterConditions[i];

                var translated = Indent(this.TranslateLogicalExpression(condition.Predicate));

                var hasOrOperatorInThis = condition.UseOrOperator;
                var hasOrOperatorInNext = !isLastCondition && filterClause.FilterConditions[i + 1].UseOrOperator;

                if (i == 0)
                {
                    if (hasOrOperatorInNext)                                // 0 == 1 or orCondition1
                        predicateString.Append('(');
                    predicateString.Append(translated);
                }
                else
                {
                    predicateString.Append(condition.UseOrOperator ? " or " : Indent("\r\n and "));

                    // e.g.  condition1 and 0 == 1 or orCondition1 or orCondition2 or orCondition3 and condition2 and condition3

                    if (!hasOrOperatorInThis && hasOrOperatorInNext)        // and 0 == 1
                        predicateString.Append('(');

                    predicateString.Append(translated);

                    if (hasOrOperatorInThis && !hasOrOperatorInNext)        // or orCondition3
                        predicateString.Append(')');
                }
            }

            return $"\r\n{method} {predicateString}";
        }


        private string CommaJoinMoveNextLine<T>(IEnumerable<T> values, string method, Func<T, string> translateMethod)
        {
            var valuesToString = string.Join(", ", values.Select(x => Indent(translateMethod(x))));
            if (valuesToString.Length > 0)
                valuesToString = $"\r\n{method} {valuesToString}";
            return valuesToString;
        }

        private string TranslateOrderByColumn(OrderByColumn orderByColumn)
        {
            return $"{this.Translate(orderByColumn.ColumnExpression)} {(orderByColumn.Direction == SortDirection.Ascending ? "asc" : "desc")}";
        }

        private string TranslateSelectColumn(SelectColumn selectColumn)
        {
            return $"{this.TranslateNonLogicalExpression(selectColumn.ColumnExpression)} as {selectColumn.Alias}";
        }

        private string TranslateSelectColumns(IReadOnlyList<SelectColumn> selectColumns)
        {
            var result = new StringBuilder();
            for (var i = 0; i < selectColumns.Count; i++)
            {
                var selectColumn = selectColumns[i];
                if (i > 0)
                    result.Append(", ");

                result.Append(Indent(this.TranslateSelectColumn(selectColumn)));
            }
            return result.ToString();
        }


        private string TranslateSqlDerivedTableExpression(SqlDerivedTableExpression node)
        {
            var cteDataSourceToString = string.Join(", ", node.CteDataSources.Select(x => $"{this.GetSimpleAlias(x.CteAlias, "cte")} as\r\n{this.Translate(x.CteBody)}"));
            if (cteDataSourceToString.Length > 0)
                cteDataSourceToString = $"\twith {cteDataSourceToString}\r\n";
            else
                cteDataSourceToString = "\t";

            var fromString = $"\r\nfrom {Indent(this.Translate(node.FromSource))}";
            var joins = JoinInNewLine(node, node.Joins);
            var whereClause = JoinPredicate(node.WhereClause, "where");
            var groupByClause = CommaJoinMoveNextLine(node.GroupByClause, "group by", this.Translate);
            var havingClause = JoinPredicate(node.HavingClause, "having");
            var top = node.Top > 0 ? $" top ({node.Top})" : string.Empty;
            var distinct = node.IsDistinct ? " distinct " : string.Empty;
            string selectList = null;
            if (node.SelectColumnCollection != null)
                selectList = this.TranslateSelectColumns(node.SelectColumnCollection.SelectColumns);
            string orderByClause;
            if (node.OrderByClause != null)
                orderByClause = CommaJoinMoveNextLine(node.OrderByClause.OrderByColumns, "order by", this.TranslateOrderByColumn);
            else
                orderByClause = string.Empty;
            string paging = string.Empty;
            if (node.RowOffset != null || node.RowsPerPage != null)
            {
                paging = $"\r\noffset {node.RowOffset ?? 0} rows";
                if (node.RowsPerPage != null)
                    paging += $" fetch next {node.RowsPerPage} rows only";
            }
            string selectClause = string.Empty;
            if (!string.IsNullOrWhiteSpace(selectList))
            {
                selectClause = $"select{distinct}{top} {selectList}";
            }
            var query = $"{cteDataSourceToString}{selectClause}{fromString}{joins}{whereClause}{groupByClause}{havingClause}{orderByClause}{paging}";
            query = $"(\r\n{Indent(query)}\r\n)";
            return query;
        }

        private string TranslateSqlLikeExpression(SqlLikeExpression sqlLikeExpression)
        {
            switch (sqlLikeExpression.NodeType)
            {
                case SqlExpressionType.LikeStartsWith:
                    return $"({this.Translate(sqlLikeExpression.Expression)} like {this.Translate(sqlLikeExpression.Pattern)} + '%')";
                case SqlExpressionType.LikeEndsWith:
                    return $"({this.Translate(sqlLikeExpression.Expression)} like '%' + {this.Translate(sqlLikeExpression.Pattern)})";
                case SqlExpressionType.LikePattern:
                    return $"({this.Translate(sqlLikeExpression.Expression)} like {this.Translate(sqlLikeExpression.Pattern)})";
                default:
                    return $"({this.Translate(sqlLikeExpression.Expression)} like '%' + {this.Translate(sqlLikeExpression.Pattern)} + '%')";
            }
        }

        /// <summary>
        ///     <para>
        ///         Renders a multi-value LIKE as one term per element, OR-joined - the shape the production
        ///         renderer produces per execution.
        ///     </para>
        ///     <para>
        ///         This translator inlines values rather than emitting placeholders, so it can show the whole
        ///         repetition using the collection it was translated with. Production cannot: there the count
        ///         belongs to the execution, not to the translation.
        ///     </para>
        /// </summary>
        private string TranslateSqlLikeAnyExpression(SqlLikeAnyExpression sqlLikeAnyExpression)
        {
            var column = this.Translate(sqlLikeAnyExpression.Expression);
            var values = GetTranslationTimeValues(sqlLikeAnyExpression.Values);

            var terms = new List<string>();
            if (values != null && !(values is string))
            {
                foreach (var value in values)
                {
                    var element = SqlParameterExpression.ConvertObjectToString(value);
                    switch (sqlLikeAnyExpression.MatchMode)
                    {
                        case LikeMatchMode.StartsWith:
                            terms.Add($"({column} like {element} + '%')");
                            break;
                        case LikeMatchMode.EndsWith:
                            terms.Add($"({column} like '%' + {element})");
                            break;
                        case LikeMatchMode.Pattern:
                            terms.Add($"({column} like {element})");
                            break;
                        default:
                            terms.Add($"({column} like '%' + {element} + '%')");
                            break;
                    }
                }
            }

            // A disjunction of nothing matches nothing, same answer the renderer gives.
            return terms.Count == 0 ? "(1 = 0)" : $"({string.Join(" or ", terms)})";
        }

        /// <summary>
        ///     <para>
        ///         The elements of a value list, read from the value the query was <em>translated</em> with -
        ///         a collection as it stands, a delimited string split the way the renderer would split it.
        ///     </para>
        ///     <para>
        ///         Only this translator can do that: production settles the count per execution. It is the same
        ///         asymmetry the multi-value LIKE already has, and it is what lets a translation test show the
        ///         whole expanded shape.
        ///     </para>
        /// </summary>
        private static System.Collections.IEnumerable GetTranslationTimeValues(SqlExpression values)
        {
            if (values is SqlDelimitedValuesExpression delimited)
            {
                var delimitedValue = (delimited.Values as SqlParameterExpression)?.Value
                                     ?? (delimited.Values as SqlLiteralExpression)?.LiteralValue;
                return SqlDelimitedValuesExpression.Split(delimitedValue, delimited.Delimiter);
            }

            return (values as SqlParameterExpression)?.Value as System.Collections.IEnumerable;
        }

        /// <summary>
        ///     Inlines a delimited string as the value list it stands for, so the expected SQL of a test shows
        ///     the values rather than the string that names them.
        /// </summary>
        private string TranslateSqlDelimitedValuesExpression(SqlDelimitedValuesExpression sqlDelimitedValuesExpression)
        {
            var values = GetTranslationTimeValues(sqlDelimitedValuesExpression);
            var elements = new List<string>();
            foreach (var value in values)
                elements.Add(SqlParameterExpression.ConvertObjectToString(value));
            return string.Join(",", elements);
        }

        private string TranslateSqlStringFunctionExpression(SqlStringFunctionExpression sqlStringFunctionExpression)
        {
            string arguments = string.Empty;
            if (sqlStringFunctionExpression.Arguments?.Count > 0)
                arguments = $", {string.Join(", ", sqlStringFunctionExpression.Arguments.Select(this.Translate))}";
            return $"{sqlStringFunctionExpression.StringFunction}({this.Translate(sqlStringFunctionExpression.StringExpression)}{arguments})";
        }

        private string TranslateSqlDatePartExpression(SqlDatePartExpression sqlDatePartExpression)
        {
            return $"datePart({sqlDatePartExpression.DatePart}, {this.Translate(sqlDatePartExpression.DateExpression)})";
        }

        private string TranslateSqlDateAddExpression(SqlDateAddExpression sqlDateAddExpression)
        {
            return $"dateAdd({sqlDateAddExpression.DatePart}, {this.Translate(sqlDateAddExpression.Interval)}, {this.Translate(sqlDateAddExpression.DateExpression)})";
        }

        private string TranslateSqlSubtractExpression(SqlDateSubtractExpression sqlDateSubtractExpression)
        {
            return $"dateSubtract({sqlDateSubtractExpression.DatePart}, {this.Translate(sqlDateSubtractExpression.StartDate)}, {this.Translate(sqlDateSubtractExpression.EndDate)})";
        }

        private string TranslateSqlCastExpression(SqlCastExpression sqlCastExpression)
        {
            return $"cast({this.Translate(sqlCastExpression.Expression)} as {this.TranslateSqlDataType(sqlCastExpression.SqlDataType)})";
        }

        private string TranslateSqlDataType(ISqlDataType sqlDataType)
        {
            string length;
            if (sqlDataType.UseMaxLength)
            {
                length = "(max)";
            }
            else
            {
                length = sqlDataType.Length != null ? $"({sqlDataType.Length})" : string.Empty;
            }
            string decimalParams = sqlDataType.Precision != null && sqlDataType.Scale != null ? $"({sqlDataType.Precision}, {sqlDataType.Scale})" : string.Empty;
            return $"{sqlDataType.DbType}{length}{decimalParams}";
        }

        private string TranslateSqlNegateExpression(SqlNegateExpression sqlNegateExpression)
        {
            return $"-{this.Translate(sqlNegateExpression.Operand)}";
        }

        private string TranslateSqlNotExpression(SqlNotExpression sqlNotExpression)
        {
            var operand = this.TranslateLogicalExpression(sqlNotExpression.Operand);
            return $"not {operand}";
        }

        //private string TranslateSqlKeywordExpression(SqlKeywordExpression sqlKeywordExpression)
        //{
        //    return sqlKeywordExpression.Keyword;
        //}

        private string TranslateSqlInValuesExpression(SqlInValuesExpression sqlInValuesExpression)
        {
            var expressionTranslated = this.Translate(sqlInValuesExpression.Expression);
            // One node either way: a collection expression joins its elements, a parameter inlines its
            // whole collection value. This translator emits values inline, so it cannot show the per-element
            // placeholders the production renderer produces for a parameter.
            var valuesTranslated = this.Translate(sqlInValuesExpression.Values);
            return $"{expressionTranslated} in ({valuesTranslated})";
        }

        /// <summary>
        ///     <para>
        ///         Renders the optional term's <em>static</em> shape: the <c>1 = 1</c> anchor plus the guarded
        ///         predicate, exactly as the production translator emits it.
        ///     </para>
        ///     <para>
        ///         This translator produces a string, not fragments, so it cannot show the term being dropped -
        ///         that decision belongs to the renderer and is only observable per execution. Translation tests
        ///         assert this shape; the dropping itself is covered by execution tests.
        ///     </para>
        /// </summary>
        private string TranslateSqlOptionalPredicateExpression(SqlOptionalPredicateExpression sqlOptionalPredicateExpression)
        {
            return $"(1 = 1 and {this.TranslateLogicalExpression(sqlOptionalPredicateExpression.Predicate)})";
        }

        private string TranslateSqlUpdateExpression(SqlUpdateExpression sqlUpdateExpression)
        {
            var updateColumns = sqlUpdateExpression.Columns.Zip(sqlUpdateExpression.Values, (c, v) => $"{c} = {this.Translate(v)}");
            var sqlQuery = this.Translate(sqlUpdateExpression.Source);
            sqlQuery = this.RemoveParenthesis(sqlQuery);
            var query = $"update {this.GetSimpleAlias(sqlUpdateExpression.DataSource)}\r\n\tset {string.Join(",\r\n\t\t", updateColumns)}\r\n";
            if (sqlUpdateExpression.Outputs?.Count > 0)
            {
                var outputColumns = sqlUpdateExpression.Outputs.Select(x => $"{this.Translate(x.ColumnExpression)} as {x.Alias}");
                query += $"output {string.Join(", ", outputColumns)}\r\n";
            }
            return query + sqlQuery;
        }

        private string TranslateSqlOutputColumnExpression(SqlOutputColumnExpression sqlOutputColumnExpression)
        {
            var source = sqlOutputColumnExpression.Source == SqlOutputSource.Inserted ? "inserted" : "deleted";
            return $"{source}.{sqlOutputColumnExpression.ColumnName}";
        }

        private string TranslateSqlDeleteExpression(SqlDeleteExpression sqlDeleteExpression)
        {
            var sqlQuery = this.Translate(sqlDeleteExpression.Source);
            sqlQuery = this.RemoveParenthesis(sqlQuery);
            var query = $"delete {this.GetSimpleAlias(sqlDeleteExpression.DataSourceAlias)}\r\n{sqlQuery}";
            return query;
        }

        private string TranslateSqlConditionalExpression(SqlConditionalExpression sqlConditionExpression)
        {
            var test = this.TranslateLogicalExpression(sqlConditionExpression.Test);
            var ifTrue = this.TranslateNonLogicalExpression(sqlConditionExpression.IfTrue);
            if (sqlConditionExpression.IfFalse is null)
                return $"case when {test} then {ifTrue} end";
            var ifFalse = this.TranslateNonLogicalExpression(sqlConditionExpression.IfFalse);
            return $"case when {test} then {ifTrue} else {ifFalse} end";
        }

        private string TranslateSqlCteReferenceExpression(SqlCteReferenceExpression sqlCteExpression)
        {
            return this.GetSimpleAlias(sqlCteExpression.CteAlias, "cte");
        }

        private string TranslateSqlAliasExpression(SqlAliasExpression sqlAliasExpression)
        {
            return sqlAliasExpression.ColumnAlias;
        }

        private string TranslateSqlTableExpression(SqlTableExpression sqlTableExpression)
        {
            return SqlTableNaming.GetQualifiedName(sqlTableExpression.SqlTable);
        }

        private string TranslateLogicalExpression(SqlExpression sqlExpression)
        {
            if (!this.IsLogicalExpression(sqlExpression))
            {
                sqlExpression = new SqlBinaryExpression(sqlExpression, new SqlLiteralExpression(true), SqlExpressionType.Equal);
            }
            return this.Translate(sqlExpression);
        }

        private string TranslateNonLogicalExpression(SqlExpression sqlExpression)
        {
            if (this.IsLogicalExpression(sqlExpression))
            {
                sqlExpression = new SqlConditionalExpression(sqlExpression, new SqlLiteralExpression(true), new SqlLiteralExpression(false));
            }
            return this.Translate(sqlExpression);
        }


        int paramCount = 0;

        private string TranslateSqlParameterExpression(SqlParameterExpression sqlParameterExpression)
        {
            //return $"@p{paramCount++}";
            return SqlParameterExpression.ConvertObjectToString(sqlParameterExpression.Value);
        }

        private string JoinTypeToString(SqlJoinType joinType)
        {
            string joinTypeString;
            switch (joinType)
            {
                case SqlJoinType.Left:
                    joinTypeString = "left join";
                    break;
                case SqlJoinType.Right:
                    joinTypeString = "right join";
                    break;
                case SqlJoinType.Inner:
                    joinTypeString = "inner join";
                    break;
                case SqlJoinType.Cross:
                    joinTypeString = "cross join";
                    break;
                case SqlJoinType.OuterApply:
                    joinTypeString = "outer apply";
                    break;
                case SqlJoinType.CrossApply:
                    joinTypeString = "cross apply";
                    break;
                case SqlJoinType.FullOuter:
                    joinTypeString = "full outer join";
                    break;
                default:
                    joinTypeString = joinType.ToString();
                    break;
            }

            return joinTypeString;
        }

        // The next three mirror Atis.Orm's SqlExpressionTranslatorBase (backlog item 15 keeps the two in step).
        private string TranslateTemplateFunction(Atis.Orm.Functions.SqlTemplateFunctionExpression node)
        {
            var text = new StringBuilder();
            foreach (var part in node.Parts)
            {
                if (part.Kind == Atis.Orm.Functions.SqlFunctionTemplatePartKind.Text)
                    text.Append(part.Text);
                else if (part.Kind == Atis.Orm.Functions.SqlFunctionTemplatePartKind.Condition)
                    text.Append(this.TranslateLogicalExpression(node.Arguments[part.ArgumentIndex]));
                else if (part.Kind == Atis.Orm.Functions.SqlFunctionTemplatePartKind.OrderByList)
                {
                    if (!(node.Arguments[part.ArgumentIndex] is Atis.Orm.Functions.SqlOverClauseExpression over) || over.OrderBy.Count == 0 || over.PartitionBy.Count > 0)
                        throw new InvalidOperationException($"'{node.FunctionName}' needs an ordering built inline in the query: Sql.Over().OrderBy(...).");
                    text.Append("ORDER BY ").Append(string.Join(", ", over.OrderBy.Select(o =>
                        this.TranslateNonLogicalExpression(o.ColumnExpression) + (o.Direction == SortDirection.Ascending ? " ASC" : " DESC"))));
                }
                else
                    text.Append(this.TranslateNonLogicalExpression(node.Arguments[part.ArgumentIndex]));
            }
            return text.ToString();
        }

        private string TranslateWindowFunction(Atis.Orm.Functions.SqlWindowFunctionExpression node)
        {
            var name = System.Text.RegularExpressions.Regex.Replace(node.Function.ToString(), "(?<=[a-z])(?=[A-Z])", "_").ToUpperInvariant();
            var arguments = string.Join(", ", node.Arguments.Select(a => this.TranslateNonLogicalExpression(a)));
            if (node.Function == Atis.Orm.Functions.SqlWindowFunction.Count && node.Arguments.Count == 0)
                arguments = "*";
            return $"{name}({arguments}) {this.TranslateOverClause(node.Over)}";
        }

        private string TranslateOverClause(Atis.Orm.Functions.SqlOverClauseExpression node)
        {
            var text = new StringBuilder("OVER (");
            if (node.PartitionBy.Count > 0)
                text.Append("PARTITION BY ").Append(string.Join(", ", node.PartitionBy.Select(p => this.TranslateNonLogicalExpression(p))));
            if (node.OrderBy.Count > 0)
            {
                if (node.PartitionBy.Count > 0)
                    text.Append(' ');
                text.Append("ORDER BY ").Append(string.Join(", ", node.OrderBy.Select(o =>
                    this.TranslateNonLogicalExpression(o.ColumnExpression) + (o.Direction == SortDirection.Ascending ? " ASC" : " DESC"))));
            }
            if (node.Frame != null)
            {
                if (node.PartitionBy.Count > 0 || node.OrderBy.Count > 0)
                    text.Append(' ');
                var f = node.Frame;
                string Bound(Atis.Orm.WindowFrameBound b, int? n)
                {
                    switch (b)
                    {
                        case Atis.Orm.WindowFrameBound.UnboundedPreceding: return "UNBOUNDED PRECEDING";
                        case Atis.Orm.WindowFrameBound.Preceding: return n + " PRECEDING";
                        case Atis.Orm.WindowFrameBound.CurrentRow: return "CURRENT ROW";
                        case Atis.Orm.WindowFrameBound.Following: return n + " FOLLOWING";
                        default: return "UNBOUNDED FOLLOWING";
                    }
                }
                text.Append(f.Mode == Atis.Orm.Functions.SqlWindowFrameMode.Rows ? "ROWS " : "RANGE ");
                text.Append(f.End.HasValue
                    ? "BETWEEN " + Bound(f.Start, f.StartOffset) + " AND " + Bound(f.End.Value, f.EndOffset)
                    : Bound(f.Start, f.StartOffset));
            }
            return text.Append(')').ToString();
        }
        private string TranslateSqlFunctionExpression(SqlFunctionExpression sqlFunctionExpression)
        {
            var arguments = sqlFunctionExpression.Arguments != null ? this.TranslateSqlFunctionArguments(sqlFunctionExpression) : string.Empty;
            return $"{sqlFunctionExpression.FunctionName}({arguments})";
        }

        private string TranslateAggregateFunction(SqlAggregateFunctionExpression node)
        {
            var name = node.Function == SqlAggregateFunction.CountBig ? "Count_Big" : node.Function.ToString();
            var arguments = this.TranslateSqlFunctionArguments(node);
            if (string.IsNullOrWhiteSpace(arguments) && (node.Function == SqlAggregateFunction.Count || node.Function == SqlAggregateFunction.CountBig))
                arguments = "1";
            return $"{name}({arguments})";
        }

        private string TranslateSqlFunctionArguments(SqlFunctionExpression sqlFunctionCallExpression)
        {
            var translation = new StringBuilder();
            foreach (var arg in sqlFunctionCallExpression.Arguments)
            {
                if (translation.Length > 0)
                {
                    translation.Append(", ");
                }
                var translated = this.TranslateNonLogicalExpression(arg);
                translation.Append(translated);
            }
            return translation.ToString();
        }


        private string TranslateSqlDataSourceColumnExpression(SqlDataSourceColumnExpression sqlDataSourceColumnExpression)
        {
            return $"{this.GetSimpleAlias(sqlDataSourceColumnExpression.DataSourceAlias)}.{sqlDataSourceColumnExpression.ColumnName}";
        }

        private string TranslateSqlExistsExpression(SqlExistsExpression sqlExistsExpression)
        {
            var sqlQuery = this.Translate(sqlExistsExpression.SubQuery);
            return $"exists{sqlQuery}";
        }

        private string TranslateSqlLiteralExpression(SqlLiteralExpression sqlLiteralExpression)
        {
            return SqlParameterExpression.ConvertObjectToString(sqlLiteralExpression.LiteralValue);
        }

        /// <summary>
        ///     <para>
        ///         Only a literal null folds, matching the production translator.
        ///     </para>
        ///     <para>
        ///         A parameter that happens to be null right now does not: production emits both spellings and
        ///         lets the renderer pick per execution (<c>NullSwitchCommandFragment</c>). This translator returns
        ///         a string, so it cannot express a switch and renders the has-value spelling - the same
        ///         static-shape convention it already uses for optional terms.
        ///     </para>
        /// </summary>
        private bool IsNull(SqlExpression sqlExpression)
        {
            return sqlExpression is SqlLiteralExpression sqlLiteralExpression
                   && sqlLiteralExpression.LiteralValue == null;
        }

        private static bool IsNeverNull(SqlExpression sqlExpression)
            => (sqlExpression is SqlLiteralExpression literal && literal.LiteralValue != null) ||
               sqlExpression is SqlParameterExpression;

        private string TranslateSqlBinaryExpression(SqlBinaryExpression sqlBinaryExpression)
        {
            if (sqlBinaryExpression.NodeType == SqlExpressionType.NullSafeEqual || sqlBinaryExpression.NodeType == SqlExpressionType.NullSafeNotEqual)
            {
                // same choices as the production translator; a parameter is written in its has-value spelling
                var isEqual = sqlBinaryExpression.NodeType == SqlExpressionType.NullSafeEqual;
                if (IsNull(sqlBinaryExpression.Right))
                    return $"({this.Translate(sqlBinaryExpression.Left)} {(isEqual ? "is null" : "is not null")})";
                if (IsNull(sqlBinaryExpression.Left))
                    return $"({this.Translate(sqlBinaryExpression.Right)} {(isEqual ? "is null" : "is not null")})";
                var l = this.TranslateNonLogicalExpression(sqlBinaryExpression.Left);
                var r = this.TranslateNonLogicalExpression(sqlBinaryExpression.Right);
                var leftNeverNull = IsNeverNull(sqlBinaryExpression.Left);
                var rightNeverNull = IsNeverNull(sqlBinaryExpression.Right);
                if (isEqual)
                    return leftNeverNull || rightNeverNull
                        ? $"({l} = {r})"
                        : $"(({l} = {r}) or (({l} is null) and ({r} is null)))";
                if (leftNeverNull && rightNeverNull)
                    return $"({l} <> {r})";
                if (rightNeverNull)
                    return $"(({l} <> {r}) or ({l} is null))";
                if (leftNeverNull)
                    return $"(({l} <> {r}) or ({r} is null))";
                return $"((({l} <> {r}) or ({l} is null) or ({r} is null)) and not (({l} is null) and ({r} is null)))";
            }
            if (sqlBinaryExpression.NodeType != SqlExpressionType.Coalesce)
            {
                if (IsNull(sqlBinaryExpression.Right))
                {
                    if (sqlBinaryExpression.NodeType == SqlExpressionType.Equal)
                        return $"({this.Translate(sqlBinaryExpression.Left)} is null)";
                    else if (sqlBinaryExpression.NodeType == SqlExpressionType.NotEqual)
                        return $"({this.Translate(sqlBinaryExpression.Left)} is not null)";
                }

                string left;
                string right;

                if (sqlBinaryExpression.NodeType == SqlExpressionType.AndAlso || sqlBinaryExpression.NodeType == SqlExpressionType.OrElse)
                {
                    left = this.TranslateLogicalExpression(sqlBinaryExpression.Left);
                    right = this.TranslateLogicalExpression(sqlBinaryExpression.Right);
                }
                else
                {
                    // if we are here then it means binary expression =, !=, >, >=, <, <=, +, -, *, /, % or bitwise operator
                    // if this is the case then this is a must that left and right cannot be further And / OR
                    // e.g      left > right        (here left/right cannot be `5 > 4 and 5 < 6`, `1 && 6`)
                    // left and right will be some type of non-binary operation
                    // in-case of equal and not equal they should be handling the null case
                    // e.g.     a_1.Field1 = a_2.Field2
                    // should be translated to
                    //          a_1.Field1 = a_2.Field2 or (a_1.Field1 is null and a_2.Field2 is null)
                    // similarly
                    //          a_1.Field1 != a_2.Field2
                    // should be translated to
                    //          a_1.Field1 != a_2.Field2 or ((a_1.Field1 is null and a_2.Field2 is not null) or (a_1.Field1 is not null and a_2.Field2 is null))

                    left = this.TranslateNonLogicalExpression(sqlBinaryExpression.Left);
                    right = this.TranslateNonLogicalExpression(sqlBinaryExpression.Right);
                }

                var op = GetOperator(sqlBinaryExpression.NodeType);

                return $"({left} {op} {right})";
            }
            else
            {
                var left = this.TranslateNonLogicalExpression(sqlBinaryExpression.Left);
                var right = this.TranslateNonLogicalExpression(sqlBinaryExpression.Right);
                return $"isNull({left}, {right})";
            }
        }

        private bool IsLogicalExpression(SqlExpression sqlExpression)
        {
            var nt = sqlExpression.NodeType;
            if (nt == SqlExpressionType.AndAlso || nt == SqlExpressionType.OrElse ||
                nt == SqlExpressionType.GreaterThan || nt == SqlExpressionType.GreaterThanOrEqual ||
                nt == SqlExpressionType.LessThan || nt == SqlExpressionType.LessThanOrEqual ||
                nt == SqlExpressionType.Equal || nt == SqlExpressionType.NotEqual || nt == SqlExpressionType.NullSafeEqual || nt == SqlExpressionType.NullSafeNotEqual ||
                nt == SqlExpressionType.Like || nt == SqlExpressionType.LikeStartsWith || nt == SqlExpressionType.LikeEndsWith ||
                nt == SqlExpressionType.LikePattern || nt == SqlExpressionType.LikeAny ||
                nt == SqlExpressionType.InValues ||
                nt == SqlExpressionType.OptionalPredicate ||
                nt == SqlExpressionType.Not || nt == SqlExpressionType.Exists
                )
                return true;

            return false;
        }

        private string RemoveParenthesis(string expression)
        {
            if (expression.StartsWith("(") && expression.EndsWith(")"))
            {
                return expression.Substring(1, expression.Length - 2).Trim();
            }
            return expression;
        }

        private static string GetOperator(SqlExpressionType exprType)
        {
            switch (exprType)
            {
                case SqlExpressionType.Add:
                    return "+";
                case SqlExpressionType.Subtract:
                    return "-";
                case SqlExpressionType.Multiply:
                    return "*";
                case SqlExpressionType.Divide:
                    return "/";
                case SqlExpressionType.Modulus:
                    return "%";
                case SqlExpressionType.Equal:
                    return "=";
                case SqlExpressionType.NotEqual:
                    return "<>";
                case SqlExpressionType.GreaterThan:
                    return ">";
                case SqlExpressionType.GreaterThanOrEqual:
                    return ">=";
                case SqlExpressionType.LessThan:
                    return "<";
                case SqlExpressionType.LessThanOrEqual:
                    return "<=";
                case SqlExpressionType.AndAlso:
                    return "and";
                case SqlExpressionType.OrElse:
                    return "or";
                //case SqlExpressionType.Like:
                //    return "like";
                default:
                    return "<opr>";
            }
        }
    }
}
