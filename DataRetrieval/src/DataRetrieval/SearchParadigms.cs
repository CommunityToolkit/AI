// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace CommunityToolkit.DataRetrieval;

/// <summary>
/// The entries of <see cref="RetrievalQuery.Metadata"/> that choose the kind of search of a <see cref="RetrievalPipeline"/>,
/// shared by the processors that write them and the pipeline that reads them.
/// </summary>
internal static class SearchParadigms
{
    /// <summary>The key of the kind of search.</summary>
    internal const string Key = "search_paradigm";

    /// <summary>The key of the number of summaries of each level of a tree search.</summary>
    internal const string ResultsPerLevelKey = "results_per_level";

    /// <summary>The vector search, or the hybrid search when the search options ask for it.</summary>
    internal const string Vector = "Vector";

    /// <summary>The collapsed-tree search of RAPTOR: the nodes of all the levels of a tree index together.</summary>
    internal const string CollapsedTree = "CollapsedTree";

    /// <summary>The search of the records about a named entity, filtered by <see cref="RetrievalSearchOptions{TRecord}.EntityFilter"/>.</summary>
    internal const string EntityFiltered = "EntityFiltered";

    /// <summary>The key of the name of the entity of <see cref="EntityFiltered"/>.</summary>
    internal const string EntityKey = "entity";
}
