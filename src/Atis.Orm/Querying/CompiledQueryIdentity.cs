using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

using Atis.Orm.Translation;

namespace Atis.Orm.Querying
{
    /// <summary>
    ///     <para>
    ///         Builds the id a compiled query reports to a <see cref="Atis.Orm.Abstractions.IQueryExecutionObserver"/>.
    ///     </para>
    ///     <para>
    ///         The id comes from what the query <em>is</em>, not from when it was created. A counter would give the same
    ///         number to different queries on two servers, and again after a restart, so statistics that many servers write
    ///         to one database would be mixed up. A hash of the command text gives every server, and every run, the same id
    ///         for the same query.
    ///     </para>
    ///     <para>
    ///         The text is not simply the SQL of the first run. An IN list, a null comparison or an optional filter changes
    ///         the SQL with the values, so two servers whose first callers sent different values would disagree. Instead the
    ///         command pieces are written out with every parameter as a plain <c>?</c> and every value-dependent piece
    ///         spelled out in full, which does not depend on any value.
    ///     </para>
    /// </summary>
    internal static class CompiledQueryIdentity
    {
        /// <summary>The id of a query made of <paramref name="fragments"/>: 32 hex characters.</summary>
        public static string FromFragments(IReadOnlyList<ICommandFragment> fragments)
        {
            var text = new StringBuilder();
            Describe(fragments, text);
            return Hash(text.ToString());
        }

        /// <summary>The id of a query made of several compiled queries (a main query and its child collections).</summary>
        public static string Combine(string parent, IReadOnlyList<string> children)
        {
            var text = new StringBuilder("parent:").Append(parent);
            foreach (var child in children)
                text.Append("|child:").Append(child ?? "-");
            return Hash(text.ToString());
        }

        private static string Hash(string text)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var hex = new StringBuilder(32);
                // 128 bits is plenty to keep different queries apart.
                for (var i = 0; i < 16; i++)
                    hex.Append(bytes[i].ToString("x2"));
                return hex.ToString();
            }
        }

        private static void Describe(IReadOnlyList<ICommandFragment> fragments, StringBuilder text)
        {
            if (fragments is null)
                return;
            foreach (var fragment in fragments)
                Describe(fragment, text);
        }

        private static void Describe(ICommandFragment fragment, StringBuilder text)
        {
            switch (fragment)
            {
                case TextCommandFragment t:
                    text.Append(t.Text);
                    break;
                case ParameterCommandFragment _:
                    text.Append('?');
                    break;
                case ExpandableParameterCommandFragment e:
                    text.Append("{list:").Append(e.EmptyListTemplate).Append('|').Append(e.ValueDelimiter).Append('}');
                    break;
                case NullSwitchCommandFragment n:
                    text.Append("{nullswitch:");
                    Describe(n.WhenNull, text);
                    text.Append('|');
                    Describe(n.WhenNotNull, text);
                    text.Append('}');
                    break;
                case RepeatingCommandFragment r:
                    text.Append("{repeat:").Append(r.Separator).Append('|').Append(r.WhenEmpty).Append('|').Append(r.ValueDelimiter).Append('|');
                    Describe(r.Template, text);
                    text.Append('}');
                    break;
                case OptionalPredicateCommandFragment o:
                    text.Append("{optional:").Append(o.GuardKind).Append('|').Append(o.ValueDelimiter).Append('|');
                    Describe(o.WhenAbsent, text);
                    text.Append('|');
                    Describe(o.WhenPresent, text);
                    text.Append('}');
                    break;
                default:
                    // A fragment type a provider added: all that is known about it is its type.
                    text.Append("{fragment:").Append(fragment?.GetType().FullName).Append('}');
                    break;
            }
        }
    }
}
