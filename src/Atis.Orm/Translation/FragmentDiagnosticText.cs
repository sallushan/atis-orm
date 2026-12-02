using System;
using System.Collections.Generic;
using System.Text;

using Atis.Orm.Abstractions;

namespace Atis.Orm.Translation
{
    /// <summary>
    ///     <para>
    ///         Joins a fragment list into readable text for error messages and logs. It is NOT the command
    ///         renderer: it needs no <see cref="IDbParameterFactory"/>, binds nothing, and never throws.
    ///     </para>
    ///     <para>
    ///         It exists for the moment something after translation fails (the element factory, for one). The
    ///         real renderer may be part of what is broken, and a failure message that hides the SQL makes the
    ///         consumer dig through the engine to find it. Parameters are shown by name only (values can be sensitive, and the
    ///         command log keeps them off by default), and value-dependent fragments are shown the way the
    ///         first execution would have rendered them.
    ///     </para>
    /// </summary>
    internal static class FragmentDiagnosticText
    {
        public static string Describe(IReadOnlyList<ICommandFragment> fragments)
        {
            var sb = new StringBuilder();
            try
            {
                Append(sb, fragments);
            }
            catch (Exception ex)
            {
                // A diagnostic must never replace the real error with its own.
                sb.Append(" /* could not finish describing the SQL: ").Append(ex.Message).Append(" */");
            }
            return sb.ToString();
        }

        private static void Append(StringBuilder sb, IReadOnlyList<ICommandFragment> fragments)
        {
            if (fragments is null)
                return;
            for (var i = 0; i < fragments.Count; i++)
                AppendOne(sb, fragments[i]);
        }

        private static void AppendOne(StringBuilder sb, ICommandFragment fragment)
        {
            switch (fragment)
            {
                case TextCommandFragment text:
                    sb.Append(text.Text);
                    break;
                case ParameterCommandFragment parameter:
                    AppendParameter(sb, parameter.QueryParameter);
                    break;
                case ExpandableParameterCommandFragment expandable:
                    sb.Append("{list ");
                    AppendParameter(sb, expandable.QueryParameter);
                    sb.Append('}');
                    break;
                case RepeatingCommandFragment repeating:
                    sb.Append("{repeat ");
                    AppendParameter(sb, repeating.QueryParameter);
                    sb.Append(" [");
                    Append(sb, repeating.Template);
                    sb.Append("] separator '").Append(repeating.Separator).Append("'}");
                    break;
                case NullSwitchCommandFragment nullSwitch:
                    Append(sb, nullSwitch.SelectBranch(SafeInitialValue(nullSwitch.QueryParameter)));
                    break;
                case OptionalPredicateCommandFragment optional:
                    Append(sb, optional.SelectBranch(SafeInitialValue(optional.QueryParameter)));
                    break;
                default:
                    // A provider-defined fragment this class cannot read: say so rather than hide it.
                    sb.Append("{").Append(fragment?.GetType().Name ?? "null").Append('}');
                    break;
            }
        }

        private static void AppendParameter(StringBuilder sb, IQueryParameter parameter)
        {
            if (parameter.ContextKey != null)
            {
                sb.Append("@{context:").Append(parameter.ContextKey).Append('}');
                return;
            }
            sb.Append("@{").Append(parameter.ParameterIdentity ?? "literal").Append('}');
        }

        private static object SafeInitialValue(IQueryParameter parameter)
            => parameter.ContextKey != null ? null : parameter.InitialValue;
    }
}
