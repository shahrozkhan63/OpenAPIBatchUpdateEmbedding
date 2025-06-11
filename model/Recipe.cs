using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace OpenAPIBatchUpdate.model
{
    public class Recipe
    {
        public long RecipeId { get; init; }
        public string RecipeName { get; init; } = string.Empty;
        public float[]? Embedding { get; set; } // populated when loaded from DB (search)
    }
}
