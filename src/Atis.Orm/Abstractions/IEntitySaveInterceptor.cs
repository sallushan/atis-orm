using System;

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
    ///         carries the values the database generated (an identity, a computed column).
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
    ///         entity to hand over; guard those with <see cref="IQueryExecutionInterceptor"/>. Hooks are
    ///         synchronous, also when the save itself is asynchronous.
    ///     </para>
    ///     <para>
    ///         Implementations are scoped: one is created for each context, so it can take what it needs from
    ///         the context in its constructor. Several can be registered; they run in registration order, and
    ///         the first one to throw stops the rest. The <c>BeforeEntitySave</c> and <c>AfterEntitySave</c>
    ///         events on the context run after them. Register with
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

    /// <summary>Data of the <c>BeforeEntitySave</c> and <c>AfterEntitySave</c> events of a <see cref="DataContext"/>.</summary>
    public sealed class EntitySaveEventArgs : EventArgs
    {
        /// <summary>Creates the arguments.</summary>
        public EntitySaveEventArgs(EntitySaveContext context)
        {
            this.Context = context ?? throw new ArgumentNullException(nameof(context));
        }

        /// <summary>What is being saved.</summary>
        public EntitySaveContext Context { get; }

        /// <summary>The entity being saved.</summary>
        public object Entity => this.Context.Entity;

        /// <summary>What the save does.</summary>
        public RecordState RecordState => this.Context.State;
    }
}
