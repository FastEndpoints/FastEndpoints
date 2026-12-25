using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Corvus.Text.Json.RuntimeEvaluator;
using static FastEndpoints.Testing.ResponseContractException;

namespace FastEndpoints.Testing;

sealed class ResponseSchema
{
    readonly SchemaGraph _graph;
    readonly JsonObject _bundle;
    readonly JsonSchemaEvaluator _evaluator;

    internal ResponseSchema(JsonElement document, JsonElement schema)
    {
        try
        {
            (_graph, _bundle) = SchemaGraph.Build(document, schema);
            _evaluator = JsonSchemaEvaluator.Compile(
                JsonSerializer.SerializeToUtf8Bytes(_bundle, new JsonSerializerOptions { MaxDepth = 128 }),
                "#/schema",
                OpenApiDocumentRules.EvaluatorOptions);
        }
        catch (Exception e) when (e is not ResponseContractException and not OutOfMemoryException)
        {
            throw Unsupported("Invalid response schema or unresolved reference. Check local component pointers and schema keywords.");
        }
    }

    internal void Validate(byte[] bytes, JsonElement body)
    {
        const int budget = 100000;
        var remaining = budget;
        try
        {
            _graph.Charge(body, ref remaining);
            if (_evaluator.Evaluate(bytes))
                return;

            // The detailed collector stores intermediate results. Avoid constructing a large result tree.
            throw SchemaViolations.CreateViolation(_evaluator, _bundle, bytes, body, skipDetails: budget - remaining > 4096);
        }
        catch (Exception e) when (e is RegexMatchTimeoutException or JsonSchemaEvaluationException)
        {
            throw Limit();
        }
        catch (Exception e) when (e is not ResponseContractException and not OutOfMemoryException)
        {
            throw Unsupported("Unable to evaluate the selected JSON Schema.");
        }
    }
}
