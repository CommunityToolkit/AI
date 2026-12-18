// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// Replaces a parameter of an expression with another one, to put the bodies of two lambdas over the same record together.
/// </summary>
internal sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
{
    /// <summary>Returns a filter that a record matches when it matches both filters, or the second one alone.</summary>
    public static Expression<Func<TRecord, bool>> And<TRecord>(Expression<Func<TRecord, bool>>? first, Expression<Func<TRecord, bool>> second)
    {
        if (first is null)
        {
            return second;
        }

        var record = first.Parameters[0];
        var secondBody = new ParameterReplacer(second.Parameters[0], record).Visit(second.Body);
        return Expression.Lambda<Func<TRecord, bool>>(Expression.AndAlso(first.Body, secondBody), record);
    }

    /// <inheritdoc/>
    protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
}
