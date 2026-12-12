using System;
using System.Threading;
using System.Threading.Tasks;

namespace Atis.Orm.Abstractions
{
    /// <summary>
    ///     What an <see cref="IEntitySaveInterceptor"/> is told about the entity being saved.
    /// </summary>
    public sealed class EntitySaveContext
    {
        /// <summary>Creates the context.</summary>
        public EntitySaveContext(object entity, Type entityType, RecordState state, int rowsAffected)
        {
            this.Entity = entity ?? throw new ArgumentNullException(nameof(entity));
            this.EntityType = entityType ?? throw new ArgumentNullException(nameof(entityType));
            this.State = state;
            this.RowsAffected = rowsAffected;
        }

        /// <summary>The entity being saved. A before-save hook may change it; the change is what gets written.</summary>
        public object Entity { get; }

        /// <summary>The static type the entity is saved as (the <c>T</c> of <c>SaveEntity&lt;T&gt;</c>).</summary>
        public Type EntityType { get; }

        /// <summary>
        ///     What the save does: <see cref="RecordState.Added"/> inserts, <see cref="RecordState.Updated"/>
        ///     updates, <see cref="RecordState.Deleted"/> deletes. An unchanged record is never handed to a hook.
        /// </summary>
        public RecordState State { get; }

        /// <summary>The rows the write affected. Only meaningful after the save, and is 0 before it.</summary>
        public int RowsAffected { get; }
    }

    /// <summary>
    ///     <para>
    ///         Hooks around the save of <em>one entity</em> through <c>SaveEntity</c> (and the progress forms of
    ///         it). The place to normalise a value before it is written, refuse an entity that breaks a rule, or
    ///         react to a row that was just written.
    ///     </para>
    ///     <para>
    ///         <see cref="BeforeSave"/> runs before the row's values are read, so a change it makes to the
    ///         entity is what gets written. <see cref="AfterSave"/> runs after the write, and the entity then
    ///         carries the values the database generated (an identity, a computed column). A hook that queries
    ///         can implement <see cref="IAsyncEntitySaveInterceptor"/> so an asynchronous save awaits it.
    ///     </para>
    ///     <para>
    ///         Both run inside whatever transaction the caller opened, and may use the context to read, write
    ///         and delete other rows -- the usual case being a parent entity that keeps a child table in step
    ///         with one of its columns. Saving another entity from a hook raises the hooks again for that one.
    ///         A hook that throws stops the save; on an <see cref="AfterSave"/> that means the caller's
    ///         transaction, if there is one, can still be rolled back.
    ///     </para>
    ///     <para>
    ///         For changes made with a LINQ <c>Update</c> or <c>Delete</c> over many rows there is no single
    ///         entity to hand over; guard those with <see cref="IQueryExecutionInterceptor"/>. These hooks are
    ///         synchronous, also when the save itself is asynchronous, unless they implement
    ///         <see cref="IAsyncEntitySaveInterceptor"/>.
    ///     </para>
    ///     <para>
    ///         Implementations are scoped: one is created for each context, so it can take what it needs from
    ///         the context in its constructor. Several can be registered; they run in registration order, and
    ///         the first one to throw stops the rest. Register with
    ///         <see cref="OrmServiceBuilder.AddEntitySaveInterceptor{TImplementation}"/>.
    ///     </para>
    /// </summary>
    public interface IEntitySaveInterceptor
    {
        /// <summary>Called before an entity is written, with the entity still changeable.</summary>
        void BeforeSave(EntitySaveContext context);

        /// <summary>Called after an entity was written (and the write was verified), with its read-back values in place.</summary>
        void AfterSave(EntitySaveContext context);
    }

    /// <summary>
    ///     Base class for a hook that cares about only one of the two moments; both do nothing until overridden.
    /// </summary>
    public abstract class EntitySaveInterceptor : IEntitySaveInterceptor
    {
        /// <inheritdoc />
        public virtual void BeforeSave(EntitySaveContext context) { }

        /// <inheritdoc />
        public virtual void AfterSave(EntitySaveContext context) { }
    }

    /// <summary>
    ///     <para>
    ///         An <see cref="IEntitySaveInterceptor"/> that can do its work without blocking a thread, for a hook that
    ///         reads or writes other rows (a parent keeping a child table in step, a check against the database).
    ///     </para>
    ///     <para>
    ///         The asynchronous saves (<c>SaveEntityAsync</c>, <c>SaveWithProgressAsync</c>) call
    ///         <see cref="BeforeSaveAsync"/> and <see cref="AfterSaveAsync"/> and await them; the synchronous saves call
    ///         <see cref="IEntitySaveInterceptor.BeforeSave"/> and <see cref="IEntitySaveInterceptor.AfterSave"/>. Make
    ///         the two forms do the same thing; <see cref="AsyncEntitySaveInterceptor"/> does that for you. A hook that
    ///         is not asynchronous keeps working in an asynchronous save: its synchronous method is called, in
    ///         registration order with the others.
    ///     </para>
    /// </summary>
    public interface IAsyncEntitySaveInterceptor : IEntitySaveInterceptor
    {
        /// <summary>The asynchronous <see cref="IEntitySaveInterceptor.BeforeSave"/>.</summary>
        Task BeforeSaveAsync(EntitySaveContext context, CancellationToken cancellationToken);

        /// <summary>The asynchronous <see cref="IEntitySaveInterceptor.AfterSave"/>.</summary>
        Task AfterSaveAsync(EntitySaveContext context, CancellationToken cancellationToken);
    }

    /// <summary>
    ///     Base class for an asynchronous hook that cares about only one of the two moments. Override the async
    ///     methods with the real work; the synchronous ones wait for them, so a synchronous save behaves the same.
    ///     Both do nothing until overridden.
    /// </summary>
    public abstract class AsyncEntitySaveInterceptor : IAsyncEntitySaveInterceptor
    {
        /// <inheritdoc />
        public virtual void BeforeSave(EntitySaveContext context)
            => this.BeforeSaveAsync(context, CancellationToken.None).GetAwaiter().GetResult();

        /// <inheritdoc />
        public virtual void AfterSave(EntitySaveContext context)
            => this.AfterSaveAsync(context, CancellationToken.None).GetAwaiter().GetResult();

        /// <inheritdoc />
        public virtual Task BeforeSaveAsync(EntitySaveContext context, CancellationToken cancellationToken) => Task.CompletedTask;

        /// <inheritdoc />
        public virtual Task AfterSaveAsync(EntitySaveContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    ///     <para>
    ///         Base class for a hook about <em>one kind of entity</em>. It is called only for an entity that is a
    ///         <typeparamref name="TEntity"/> (the object being saved, so a derived entity matches too); every other
    ///         entity passes by. The overrides get the entity already typed, so there is no cast and no type check:
    ///     </para>
    ///     <code>
    ///     public class InvoiceHooks : EntitySaveInterceptor&lt;Invoice&gt;
    ///     {
    ///         protected override void BeforeSave(Invoice invoice, EntitySaveContext context)
    ///             =&gt; invoice.Number = invoice.Number.Trim();
    ///     }
    ///     </code>
    ///     <para>
    ///         For each moment there is a synchronous override and an asynchronous one. Override whichever suits the
    ///         work. The asynchronous one defaults to calling the synchronous one, so a hook that never awaits needs only
    ///         that. An asynchronous save awaits the asynchronous override; a synchronous save waits for it.
    ///         Register it like any hook, with <see cref="OrmServiceBuilder.AddEntitySaveInterceptor{TImplementation}"/>.
    ///         For a hook that is one short method, see the <c>OnBeforeEntitySave</c> and <c>OnAfterEntitySave</c>
    ///         methods on the context configuration.
    ///     </para>
    /// </summary>
    /// <typeparam name="TEntity">The kind of entity this hook is about.</typeparam>
    public abstract class EntitySaveInterceptor<TEntity> : AsyncEntitySaveInterceptor
    {
        /// <inheritdoc />
        public sealed override Task BeforeSaveAsync(EntitySaveContext context, CancellationToken cancellationToken)
            => context.Entity is TEntity entity ? this.BeforeSaveAsync(entity, context, cancellationToken) : Task.CompletedTask;

        /// <inheritdoc />
        public sealed override Task AfterSaveAsync(EntitySaveContext context, CancellationToken cancellationToken)
            => context.Entity is TEntity entity ? this.AfterSaveAsync(entity, context, cancellationToken) : Task.CompletedTask;

        /// <summary>Called before a <typeparamref name="TEntity"/> is written, with the entity still changeable.</summary>
        protected virtual void BeforeSave(TEntity entity, EntitySaveContext context) { }

        /// <summary>Called after a <typeparamref name="TEntity"/> was written and verified, with its read-back values in place.</summary>
        protected virtual void AfterSave(TEntity entity, EntitySaveContext context) { }

        /// <summary>The asynchronous <see cref="BeforeSave(TEntity, EntitySaveContext)"/>; by default it calls that.</summary>
        protected virtual Task BeforeSaveAsync(TEntity entity, EntitySaveContext context, CancellationToken cancellationToken)
        {
            this.BeforeSave(entity, context);
            return Task.CompletedTask;
        }

        /// <summary>The asynchronous <see cref="AfterSave(TEntity, EntitySaveContext)"/>; by default it calls that.</summary>
        protected virtual Task AfterSaveAsync(TEntity entity, EntitySaveContext context, CancellationToken cancellationToken)
        {
            this.AfterSave(entity, context);
            return Task.CompletedTask;
        }
    }
}
