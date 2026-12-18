// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;
using Microsoft.Extensions.VectorData;

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// The two searches of a tree index, as RAPTOR has them: the collapsed tree, which a <see cref="RetrievalPipeline"/>
/// runs when this processor is among its query processors, and the tree traversal of <see cref="TraverseAsync"/>.
/// Best for exploratory or thematic queries.
/// </summary>
/// <remarks>
/// A tree index has the passages of the documents at level 0, a summary of each document at level 1 and a summary
/// of the corpus at level 2, in the same collection, as <c>TreeIndexProcessor</c> writes them. The collapsed tree
/// searches the nodes of all the levels together; the tree traversal goes down from the roots, through the children
/// of the nodes it chooses (https://arxiv.org/abs/2401.18059).
/// </remarks>
public class TreeSearchRetriever : RetrievalQueryProcessor
{
    /// <summary>The most summaries of each level that the collapsed-tree search of the pipeline keeps.</summary>
    public int ResultsPerLevel { get; init; } = 3;

    /// <inheritdoc/>
    /// <remarks>
    /// After an <see cref="AdaptiveRouter"/>, the tree is searched only when the router chooses it.
    /// </remarks>
    public override Task<RetrievalQuery> ProcessAsync(
        RetrievalQuery query, CancellationToken cancellationToken = default)
    {
        if (!query.Metadata.ContainsKey(SearchParadigms.Key))
        {
            query.Metadata[SearchParadigms.Key] = SearchParadigms.CollapsedTree;
        }

        query.Metadata[SearchParadigms.ResultsPerLevelKey] = ResultsPerLevel;
        return Task.FromResult(query);
    }

    /// <summary>
    /// Goes down a tree index from its roots to its passages, as the tree traversal of RAPTOR does: at each level,
    /// the <paramref name="top"/> nodes closest to the query among the children of the nodes chosen at the level above.
    /// </summary>
    /// <remarks>
    /// The roots are the nodes of level 2 and the passages those of level 0. When a level has no nodes, the traversal
    /// starts at the level below it. Each level is a search filtered by the level and by the parents, so the
    /// collection must filter on the level and on a list of parent ids.
    /// </remarks>
    /// <param name="collection">The collection of the tree index.</param>
    /// <param name="query">The query.</param>
    /// <param name="contentSelector">Returns the text of a node.</param>
    /// <param name="levelSelector">Returns the level of a node: 0 for a passage.</param>
    /// <param name="parentIdSelector">Returns the id of the parent of a node.</param>
    /// <param name="idSelector">Returns the id of a node, as the <paramref name="parentIdSelector"/> of its children returns it.</param>
    /// <param name="top">The number of nodes chosen at each level.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The chosen nodes of every level, from the roots down, and in the order of the search within a level.</returns>
    public static async Task<IList<RetrievalChunk>> TraverseAsync<TKey, TRecord>(
        VectorStoreCollection<TKey, TRecord> collection,
        string query,
        Func<TRecord, string> contentSelector,
        Expression<Func<TRecord, int>> levelSelector,
        Expression<Func<TRecord, string?>> parentIdSelector,
        Func<TRecord, string?> idSelector,
        int top = 5,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        where TRecord : class
    {
        const int RootLevel = 2;

        var parentIdOf = parentIdSelector.Compile();
        var results = new List<RetrievalChunk>();

        // The ids of the nodes chosen at the level above, or null before the first level with nodes.
        List<string>? parents = null;
        for (int level = RootLevel; level >= 0; level--)
        {
            int found = 0;
            var chosen = new List<string>();
            var options = new VectorSearchOptions<TRecord> { Filter = LevelFilter(levelSelector, level, parentIdSelector, parents) };

            // The collection returns the best results first. Their scores are similarities or distances,
            // depending on its distance function, so the order of the search is kept, not the scores.
            await foreach (var hit in collection.SearchAsync(query, top, options, cancellationToken))
            {
                if (hit.Record is null)
                {
                    continue;
                }

                found++;
                var id = idSelector(hit.Record);
                var chunk = new RetrievalChunk(contentSelector(hit.Record), hit.Score ?? 0);
                chunk.Record["level"] = level;
                chunk.Record["id"] = id;
                chunk.Record["parent_id"] = parentIdOf(hit.Record);
                results.Add(chunk);

                if (id is not null)
                {
                    chosen.Add(id);
                }
            }

            // A level without nodes, above the first level with nodes: the traversal starts below it.
            if (found == 0 && parents is null)
            {
                continue;
            }

            // The chosen nodes have no children to look for.
            if (chosen.Count == 0)
            {
                break;
            }

            parents = chosen;
        }

        return results;
    }

    // The records of a level, children of the given parents unless they are null.
    private static Expression<Func<TRecord, bool>> LevelFilter<TRecord>(
        Expression<Func<TRecord, int>> levelSelector,
        int level,
        Expression<Func<TRecord, string?>> parentIdSelector,
        List<string>? parents)
    {
        var record = levelSelector.Parameters[0];
        Expression filter = Expression.Equal(levelSelector.Body, Expression.Constant(level));
        if (parents is not null)
        {
            var parentId = new ParameterReplacer(parentIdSelector.Parameters[0], record).Visit(parentIdSelector.Body);
            filter = Expression.AndAlso(
                filter,
                Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(string)], Expression.Constant(parents.ToArray()), parentId));
        }

        return Expression.Lambda<Func<TRecord, bool>>(filter, record);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
