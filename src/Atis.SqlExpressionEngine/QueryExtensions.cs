using System;
using System.Linq.Expressions;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using Atis.SqlExpressionEngine.ExpressionExtensions;

namespace Atis.SqlExpressionEngine
{
    public static class QueryExtensions
    {
        public static T Table<T>()
        {
            throw new NotImplementedException();
        }

        public static T Schema<T>(this IQueryable<T> source)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        ///     <para>
        ///         A value taken from every row of the group handed to <c>GroupBy(...).Select(g => ...)</c>. It only
        ///         exists inside a query and is translated to the selected expression, so it can be passed to any
        ///         SQL function that works on a column:
        ///     </para>
        ///     <code>
        ///     .GroupBy(e => e.DeptId)
        ///     .Select(g => new
        ///     {
        ///         g.Key,
        ///         Sd = SqlServerFunctions.Stdev(g.SelectField(y => y.Salary)),
        ///         Total = SqlServerFunctions.Sum(g.SelectField(y => y.Price * y.Qty)),
        ///     })
        ///     </code>
        ///     <para>
        ///         Nothing checks that the function around it is an aggregate. Used on its own it writes a plain
        ///         column into a grouped query, which the database rejects.
        ///     </para>
        /// </summary>
        /// <typeparam name="TKey">The grouping key type.</typeparam>
        /// <typeparam name="TRow">The row type of the group.</typeparam>
        /// <typeparam name="TField">The type of the selected value.</typeparam>
        /// <param name="group">The group.</param>
        /// <param name="selector">Picks the value (a column or an expression over the columns) from one row.</param>
        public static TField SelectField<TKey, TRow, TField>(this IGrouping<TKey, TRow> group, Func<TRow, TField> selector)
        {
            throw new Atis.SqlExpressionEngine.Exceptions.DirectCallNotSupportedException(nameof(SelectField));
        }

        public static IQueryable<T> From<T>(this IQueryProvider provider, Expression<Func<T>> dataSources)
        {
            if (provider is null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            return provider.CreateQuery<T>(
                Expression.Call(
                    typeof(QueryExtensions),
                    nameof(From),
                    new Type[] { typeof(T) },
                    Expression.Constant(provider),
                    dataSources));
        }

        public static IQueryable<T> DataSet<T>(this IQueryProvider provider)
        {
            if (provider is null)
            {
                throw new ArgumentNullException(nameof(provider));
            }

            return provider.CreateQuery<T>(
                Expression.Call(
                    typeof(QueryExtensions),
                    nameof(DataSet),
                    new Type[] { typeof(T) },
                    Expression.Constant(provider)));
        }

        public static IQueryable<R> LeftJoin<T, TJoin, R>(this IQueryable<T> source, IQueryable<TJoin> otherSource, Expression<Func<T, TJoin, R>> newSourceFactory, Expression<Func<R, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (newSourceFactory is null)
            {
                throw new ArgumentNullException(nameof(newSourceFactory));
            }

            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }

            return source.Provider.CreateQuery<R>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, IQueryable<TJoin>, Expression<Func<T, TJoin, R>>, Expression<Func<R, bool>>, IQueryable<R>>(LeftJoin).Method,
                    source.Expression, otherSource.Expression, Expression.Quote(newSourceFactory), Expression.Quote(joinPredicate)));
        }

        public static IQueryable<R> RightJoin<T, TJoin, R>(this IQueryable<T> source, IQueryable<TJoin> otherSource, Expression<Func<T, TJoin, R>> newSourceFactory, Expression<Func<R, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (newSourceFactory is null)
            {
                throw new ArgumentNullException(nameof(newSourceFactory));
            }

            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }

            return source.Provider.CreateQuery<R>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, IQueryable<TJoin>, Expression<Func<T, TJoin, R>>, Expression<Func<R, bool>>, IQueryable<R>>(RightJoin).Method,
                    source.Expression, otherSource.Expression, Expression.Quote(newSourceFactory), Expression.Quote(joinPredicate)));
        }

        public static IQueryable<R> InnerJoin<T, TJoin, R>(this IQueryable<T> source, IQueryable<TJoin> otherSource, Expression<Func<T, TJoin, R>> newSourceFactory, Expression<Func<R, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (newSourceFactory is null)
            {
                throw new ArgumentNullException(nameof(newSourceFactory));
            }

            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }

            return source.Provider.CreateQuery<R>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, IQueryable<TJoin>, Expression<Func<T, TJoin, R>>, Expression<Func<R, bool>>, IQueryable<R>>(InnerJoin).Method,
                    source.Expression, otherSource.Expression, Expression.Quote(newSourceFactory), Expression.Quote(joinPredicate)));
        }

        public static IQueryable<T> LeftJoin<T, TJoin>(this IQueryable<T> source, Expression<Func<T, TJoin>> otherSource, Expression<Func<T, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, TJoin>>, Expression<Func<T, bool>>, IQueryable<T>>(LeftJoin).Method,
                    source.Expression, Expression.Quote(otherSource), Expression.Quote(joinPredicate)));
        }

        public static IQueryable<T> RightJoin<T, TJoin>(this IQueryable<T> source, Expression<Func<T, TJoin>> otherSource, Expression<Func<T, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, TJoin>>, Expression<Func<T, bool>>, IQueryable<T>>(RightJoin).Method,
                    source.Expression, Expression.Quote(otherSource), Expression.Quote(joinPredicate)));
        }

        public static IQueryable<T> InnerJoin<T, TJoined>(this IQueryable<T> source, Expression<Func<T, TJoined>> otherSource, Expression<Func<T, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }
            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }
            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }
            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, TJoined>>, Expression<Func<T, bool>>, IQueryable<T>>(InnerJoin).Method,
                    source.Expression, Expression.Quote(otherSource), Expression.Quote(joinPredicate)));
        }

        public static IQueryable<R> CrossApply<T, TJoin, R>(this IQueryable<T> source, Expression<Func<T, IQueryable<TJoin>>> otherSource, Expression<Func<T, TJoin, R>> newSourceFactory)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (newSourceFactory is null)
            {
                throw new ArgumentNullException(nameof(newSourceFactory));
            }

            return source.Provider.CreateQuery<R>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, IQueryable<TJoin>>>, Expression<Func<T, TJoin, R>>, IQueryable<R>>(CrossApply).Method,
                    source.Expression, Expression.Quote(otherSource), Expression.Quote(newSourceFactory)));
        }

        public static IQueryable<R> OuterApply<T, TJoin, R>(this IQueryable<T> source, Expression<Func<T, IQueryable<TJoin>>> otherSource, Expression<Func<T, TJoin, R>> newSourceFactory)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (newSourceFactory is null)
            {
                throw new ArgumentNullException(nameof(newSourceFactory));
            }

            return source.Provider.CreateQuery<R>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, IQueryable<TJoin>>>, Expression<Func<T, TJoin, R>>, IQueryable<R>>(OuterApply).Method,
                    source.Expression, Expression.Quote(otherSource), Expression.Quote(newSourceFactory)));
        }

        //public static IQueryable<IGrouping<T, R>> Having<T, R>(this IQueryable<IGrouping<T, R>> grouping, Expression<Func<IGrouping<T, R>, bool>> predicate)
        //{
        //    if (grouping is null)
        //    {
        //        throw new ArgumentNullException(nameof(grouping));
        //    }

        //    if (predicate is null)
        //    {
        //        throw new ArgumentNullException(nameof(predicate));
        //    }

        //    return grouping.Provider.CreateQuery<IGrouping<T, R>>(
        //        Expression.Call(
        //            null,
        //            new Func<IQueryable<IGrouping<T, R>>, Expression<Func<IGrouping<T, R>, bool>>, IQueryable<IGrouping<T, R>>>(Having).Method,
        //            grouping.Expression, Expression.Quote(predicate)));
        //}

        public static IQueryable<T> Having<T>(this IQueryable<T> grouping, Expression<Func<IGrouping<T, T>, bool>> predicate)
        {
            if (grouping is null)
            {
                throw new ArgumentNullException(nameof(grouping));
            }

            if (predicate is null)
            {
                throw new ArgumentNullException(nameof(predicate));
            }

            return grouping.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<IGrouping<T, T>, bool>>, IQueryable<T>>(Having).Method,
                    grouping.Expression, Expression.Quote(predicate)));
        }

        public static IQueryable<T> HavingOr<T>(this IQueryable<T> source, Expression<Func<IGrouping<T, T>, bool>> predicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (predicate is null)
            {
                throw new ArgumentNullException(nameof(predicate));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<IGrouping<T, T>, bool>>, IQueryable<T>>(HavingOr).Method,
                    source.Expression, Expression.Quote(predicate)));
        }

        public static IQueryable<T> Paging<T>(this IQueryable<T> source, int pageNumber, int pageSize)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, int, int, IQueryable<T>>(Paging).Method,
                    source.Expression, Expression.Constant(pageNumber), Expression.Constant(pageSize)));
        }

        public static IQueryable<T> UnionAll<T>(this IQueryable<T> source, IQueryable<T> otherSource)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, IQueryable<T>, IQueryable<T>>(UnionAll).Method,
                    source.Expression, otherSource.Expression));
        }

        public static IQueryable<T> RecursiveUnion<T>(this IQueryable<T> source, Expression<Func<IQueryable<T>, IQueryable<T>>> recursiveMember)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (recursiveMember is null)
            {
                throw new ArgumentNullException(nameof(recursiveMember));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<IQueryable<T>, IQueryable<T>>>, IQueryable<T>>(RecursiveUnion).Method,
                    source.Expression, Expression.Quote(recursiveMember)));
        }

        /// <summary>
        ///     Sorts the rows by the key, largest first. Same as <c>OrderByDescending</c>; the result is still a
        ///     query of the source rows, so <c>.OrderByDesc(b =&gt; b.Year).Take(1)</c> gives one row.
        /// </summary>
        public static IQueryable<TSource> OrderByDesc<TSource, TKey>(this IQueryable<TSource> source, Expression<Func<TSource, TKey>> keySelector)
        {
            // this method is for backward compatibility
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (keySelector is null)
            {
                throw new ArgumentNullException(nameof(keySelector));
            }

            return source.Provider.CreateQuery<TSource>(
                Expression.Call(
                    null,
                    new Func<IQueryable<TSource>, Expression<Func<TSource, TKey>>, IQueryable<TSource>>(OrderByDesc).Method,
                    source.Expression, Expression.Quote(keySelector)));
        }

        public static IQueryable<TSource> Top<TSource>(this IQueryable<TSource> source, int count)
        {
            // same as Take
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            return source.Provider.CreateQuery<TSource>(
                Expression.Call(
                    null,
                    new Func<IQueryable<TSource>, int, IQueryable<TSource>>(Queryable.Take).Method,
                    source.Expression, Expression.Constant(count)));
        }

        public static IQueryable<T> WhereOr<T>(this IQueryable<T> source, Expression<Func<T, bool>> predicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (predicate is null)
            {
                throw new ArgumentNullException(nameof(predicate));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, bool>>, IQueryable<T>>(WhereOr).Method,
                    source.Expression, Expression.Quote(predicate)));
        }

        public static IQueryable<R> FullOuterJoin<T, TJoin, R>(this IQueryable<T> source, IQueryable<TJoin> otherSource, Expression<Func<T, TJoin, R>> newSourceFactory, Expression<Func<R, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (otherSource is null)
            {
                throw new ArgumentNullException(nameof(otherSource));
            }

            if (newSourceFactory is null)
            {
                throw new ArgumentNullException(nameof(newSourceFactory));
            }

            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }

            return source.Provider.CreateQuery<R>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, IQueryable<TJoin>, Expression<Func<T, TJoin, R>>, Expression<Func<R, bool>>, IQueryable<R>>(FullOuterJoin).Method,
                    source.Expression, otherSource.Expression, Expression.Quote(newSourceFactory), Expression.Quote(joinPredicate)));
        }

        public static IQueryable<T> FullOuterJoin<T>(this IQueryable<T> source, Expression<Func<T, T, bool>> joinPredicate)
        {
            if (source is null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (joinPredicate is null)
            {
                throw new ArgumentNullException(nameof(joinPredicate));
            }

            return source.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, T, bool>>, IQueryable<T>>(FullOuterJoin).Method,
                    source.Expression, Expression.Quote(joinPredicate)));
        }

        public static int Update<T>(this IQueryable<T> query, Expression<Func<T, T>> tableUpdateFields, Expression<Func<T, bool>> predicate)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (tableUpdateFields is null)
                throw new ArgumentNullException(nameof(tableUpdateFields));
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            var q = query.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, T>>, Expression<Func<T, bool>>, int>(Update).Method,
                    query.Expression, Expression.Quote(tableUpdateFields), Expression.Quote(predicate)));
            return query.Provider.Execute<int>(q.Expression);
        }

        public static int Update<T, R>(this IQueryable<T> query, Expression<Func<T, R>> tableSelection, Expression<Func<T, R>> tableUpdateFields, Expression<Func<T, bool>> predicate)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (tableSelection is null)
                throw new ArgumentNullException(nameof(tableSelection));
            if (tableUpdateFields is null)
                throw new ArgumentNullException(nameof(tableUpdateFields));
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            var q = query.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, R>>, Expression<Func<T, R>>, Expression<Func<T, bool>>, int>(Update).Method,
                    query.Expression, Expression.Quote(tableSelection), Expression.Quote(tableUpdateFields), Expression.Quote(predicate)));
            return query.Provider.Execute<int>(q.Expression);
        }

        /// <summary>
        ///     Builds an UPDATE that returns columns from the post-update row image. The output
        ///     selector is an object array so callers can select any number of differently typed
        ///     columns while keeping every selection in the expression tree.
        /// </summary>
        public static IReadOnlyList<IReadOnlyDictionary<string, object>> Update<T>(
            this IQueryable<T> query,
            Expression<Func<T, T>> tableUpdateFields,
            Expression<Func<T, bool>> predicate,
            Expression<Func<T, object[]>> outputFields)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (tableUpdateFields is null)
                throw new ArgumentNullException(nameof(tableUpdateFields));
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            if (outputFields is null)
                throw new ArgumentNullException(nameof(outputFields));

            var call = Expression.Call(
                null,
                new Func<IQueryable<T>, Expression<Func<T, T>>, Expression<Func<T, bool>>, Expression<Func<T, object[]>>, IReadOnlyList<IReadOnlyDictionary<string, object>>>(Update).Method,
                query.Expression,
                Expression.Quote(tableUpdateFields),
                Expression.Quote(predicate),
                Expression.Quote(outputFields));
            var outputQuery = query.Provider.CreateQuery<Dictionary<string, object>>(call);
            return new List<Dictionary<string, object>>(outputQuery);
        }

        /// <summary>
        ///     Builds an UPDATE against a selected table in a multi-source query and returns columns
        ///     from that table's post-update row image.
        /// </summary>
        public static IReadOnlyList<IReadOnlyDictionary<string, object>> Update<T, R>(
            this IQueryable<T> query,
            Expression<Func<T, R>> tableSelection,
            Expression<Func<T, R>> tableUpdateFields,
            Expression<Func<T, bool>> predicate,
            Expression<Func<T, object[]>> outputFields)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (tableSelection is null)
                throw new ArgumentNullException(nameof(tableSelection));
            if (tableUpdateFields is null)
                throw new ArgumentNullException(nameof(tableUpdateFields));
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            if (outputFields is null)
                throw new ArgumentNullException(nameof(outputFields));

            var call = Expression.Call(
                null,
                new Func<IQueryable<T>, Expression<Func<T, R>>, Expression<Func<T, R>>, Expression<Func<T, bool>>, Expression<Func<T, object[]>>, IReadOnlyList<IReadOnlyDictionary<string, object>>>(Update).Method,
                query.Expression,
                Expression.Quote(tableSelection),
                Expression.Quote(tableUpdateFields),
                Expression.Quote(predicate),
                Expression.Quote(outputFields));
            var outputQuery = query.Provider.CreateQuery<Dictionary<string, object>>(call);
            return new List<Dictionary<string, object>>(outputQuery);
        }

        public static int Delete<T>(this IQueryable<T> query, Expression<Func<T, bool>> predicate)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            var q = query.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, bool>>, int>(Delete).Method,
                    query.Expression, Expression.Quote(predicate)));
            return query.Provider.Execute<int>(q.Expression);
        }

        public static int Delete<T, R>(this IQueryable<T> query, Expression<Func<T, R>> tableSelection, Expression<Func<T, bool>> predicate)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (tableSelection is null)
                throw new ArgumentNullException(nameof(tableSelection));
            if (predicate is null)
                throw new ArgumentNullException(nameof(predicate));
            var q = query.Provider.CreateQuery<T>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, R>>, Expression<Func<T, bool>>, int>(Delete).Method,
                    query.Expression, Expression.Quote(tableSelection), Expression.Quote(predicate)));
            return query.Provider.Execute<int>(q.Expression);
        }

        public static IQueryable<R> Select<R>(this IQueryProvider db, Expression<Func<R>> selector)
        {
            if (db is null)
                throw new ArgumentNullException(nameof(db));
            if (selector is null)
                throw new ArgumentNullException(nameof(selector));

            return db.CreateQuery<R>(
                Expression.Call(
                    typeof(QueryExtensions),
                    nameof(Select),
                    new Type[] { typeof(R) },
                    Expression.Constant(db),
                    selector));
        }

        /// <summary>Inserts one row using the members initialized by <paramref name="insertFields"/>.</summary>
        public static int Insert<T>(this IQueryable<T> query, Expression<Func<T>> insertFields)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (insertFields is null)
                throw new ArgumentNullException(nameof(insertFields));

            return query.Provider.Execute<int>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T>>, int>(Insert).Method,
                    query.Expression,
                    Expression.Quote(insertFields)));
        }

        /// <summary>Inserts one row and returns columns from its inserted row image.</summary>
        public static IReadOnlyList<IReadOnlyDictionary<string, object>> Insert<T>(
            this IQueryable<T> query,
            Expression<Func<T>> insertFields,
            Expression<Func<T, object[]>> outputFields)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (insertFields is null)
                throw new ArgumentNullException(nameof(insertFields));
            if (outputFields is null)
                throw new ArgumentNullException(nameof(outputFields));

            var call = Expression.Call(
                null,
                new Func<IQueryable<T>, Expression<Func<T>>, Expression<Func<T, object[]>>, IReadOnlyList<IReadOnlyDictionary<string, object>>>(Insert).Method,
                query.Expression,
                Expression.Quote(insertFields),
                Expression.Quote(outputFields));
            var outputQuery = query.Provider.CreateQuery<Dictionary<string, object>>(call);
            return new List<Dictionary<string, object>>(outputQuery);
        }

        /// <summary>
        ///     <para>
        ///         Narrows the query's select list to <paramref name="fields"/> and returns each row as
        ///         a dictionary keyed by the member each field selects.
        ///     </para>
        ///     <para>
        ///         For a caller whose column list is only known at run time. Nothing can be written in
        ///         source to project onto — an anonymous type would have to be emitted and a generic
        ///         closed over its members by reflection — so the shape is a dictionary, which carries
        ///         its own names and needs no type at all.
        ///     </para>
        ///     <para>
        ///         Keys are the <em>member</em> names, not the mapped column names, so
        ///         <c>row[nameof(Student.Name)]</c> reads a column named anything. They are compared
        ///         case-insensitively, the way a database treats identifiers.
        ///     </para>
        ///     <para>
        ///         This shapes the query and nothing more: the result is an <see cref="IQueryable{T}"/>,
        ///         so it is executed by the ordinary <c>ToList</c> or the ORM's <c>ToListAsync</c> like
        ///         any other query. Each field must select a member — a computed value has no member to
        ///         name the key by, and is rejected rather than given an invented one.
        ///     </para>
        /// </summary>
        /// <param name="fields">The fields to select, as <c>x =&gt; new object[] { x.A, x.B }</c>.</param>
        public static IQueryable<IReadOnlyDictionary<string, object>> SelectFields<T>(
            this IQueryable<T> query,
            Expression<Func<T, object[]>> fields)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            if (fields is null)
                throw new ArgumentNullException(nameof(fields));

            return query.Provider.CreateQuery<IReadOnlyDictionary<string, object>>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, Expression<Func<T, object[]>>, IQueryable<IReadOnlyDictionary<string, object>>>(SelectFields).Method,
                    query.Expression,
                    Expression.Quote(fields)));
        }

        public static int BulkInsert<T>(this IQueryable<T> query)
        {
            if (query is null)
                throw new ArgumentNullException(nameof(query));
            return query.Provider.Execute<int>(
                Expression.Call(
                    null,
                    new Func<IQueryable<T>, int>(BulkInsert).Method,
                    query.Expression));
        }
    }
}
