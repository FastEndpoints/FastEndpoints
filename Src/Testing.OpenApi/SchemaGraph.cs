using System.Text.Json;
using System.Text.Json.Nodes;
using Corvus.Text.Json.RuntimeEvaluator;
using static FastEndpoints.Testing.ResponseContractException;

namespace FastEndpoints.Testing;

// Copy only reachable schemas. Local pointers remain anchored at the OpenAPI document root.
// Examples, defaults and other annotation values are data, never reference locations.
sealed class SchemaGraph
{
    // Corvus can ignore malformed assertions. Check their shape against its embedded meta-schema first.
    static readonly JsonSchemaEvaluator _metaSchema = JsonSchemaEvaluator.Compile(
        """{"$ref":"https://json-schema.org/draft/2020-12/schema"}""", OpenApiDocumentRules.EvaluatorOptions);

    readonly List<SchemaGraph> _inPlace = [];
    readonly Dictionary<string, SchemaGraph> _properties = new(StringComparer.Ordinal);
    readonly List<SchemaGraph> _prefixItems = [];
    Dictionary<string, SchemaGraph>? _dependencies;
    List<(JsonSchemaEvaluator Pattern, SchemaGraph Schema)>? _patterns;
    List<List<SchemaGraph>>? _alternatives;
    SchemaGraph? _items;
    SchemaGraph? _contains;
    SchemaGraph? _unevaluatedProperties;
    SchemaGraph? _additionalProperties;
    SchemaGraph? _propertyNames;
    int _weight = 1;
    bool _unique;
    List<SchemaGraph>? _composed;
    JsonArray? _required;
    JsonObject? _dependentRequired;
    bool _conditional;
    bool _writeOnly;
    bool _ready;

    internal static (SchemaGraph Graph, JsonObject Bundle) Build(JsonElement document, JsonElement schema)
    {
        var components = new JsonObject();
        var bundle = new JsonObject
        {
            ["schema"] = Copy(schema),
            ["components"] = new JsonObject { ["schemas"] = components }
        };
        var visited = new Dictionary<JsonNode, SchemaGraph>();
        var responseChildren = new Dictionary<SchemaGraph, List<SchemaGraph>>();
        var root = Visit(bundle["schema"], 0);
        var remaining = 32768;
        foreach (var node in visited.Values)
            node.CheckCycles([], ref remaining);

        if (visited.Values.Any(node => node._writeOnly) && visited.Values.Any(node => node._required is not null))
        {
            var hasDependencies = visited.Values.Any(node => node._dependentRequired is not null || node._dependencies is not null);
            var pending = new Stack<SchemaGraph>();
            pending.Push(root);
            while (pending.TryPop(out var node))
            {
                if (!responseChildren.Remove(node, out var children))
                    continue;

                node.CheckWriteOnly(hasDependencies, ref remaining);
                foreach (var child in children)
                    pending.Push(child);
            }
        }

        return (root, bundle);

        static JsonNode? Copy(JsonElement value)
        {
            var json = value.GetRawText();
            if (!_metaSchema.Evaluate(json))
                throw Unsupported("Invalid JSON Schema. Check the response schema keywords and their values.");

            return JsonNode.Parse(json, documentOptions: new() { MaxDepth = 128 });
        }

        static void CheckResource(JsonObject obj)
        {
            if (obj.ContainsKey("$id"))
                throw Unsupported("Use local schema pointers without resource rebasing.");
            if (obj.Remove("$schema", out var dialect))
                OpenApiDocumentRules.CheckDialect(dialect?.GetValue<string>());
        }

        JsonNode? ResolveSchemaTarget(JsonElement reference)
        {
            var path = OpenApiDocumentRules.Pointer(reference, "schemas");
            if (!components.TryGetPropertyValue(path[2], out var target))
                components[path[2]] = target = Copy(document.GetProperty("components"u8).GetProperty("schemas"u8).GetProperty(path[2]));

            for (var i = 3; i < path.Length; i++)
            {
                CheckResource(target!.AsObject());
                var keyword = path[i];
                target = target?[keyword];
                if (keyword is "properties" or "patternProperties" or "$defs" or "dependentSchemas")
                    target = target?[path[++i]];
                else if (keyword is "allOf" or "oneOf" or "anyOf" or "prefixItems")
                    target = target?[int.Parse(path[++i], System.Globalization.CultureInfo.InvariantCulture)];
                else if (keyword is not ("not" or "if" or "then" or "else" or "items" or "contains" or "additionalProperties" or
                                         "propertyNames" or "unevaluatedProperties" or "unevaluatedItems"))
                    throw Unsupported("Reference target is not a schema.");
            }

            return target;
        }

        SchemaGraph Visit(JsonNode? node, int depth)
        {
            if (node is null || node.GetValueKind() is not (JsonValueKind.Object or JsonValueKind.True or JsonValueKind.False))
                throw Unsupported("Expected an object or boolean JSON Schema.");
            if (visited.TryGetValue(node, out var existing))
                return existing;
            if (visited.Count >= 1024 || depth > 64)
                throw Limit();

            var graph = new SchemaGraph();
            visited.Add(node, graph);
            if (node is not JsonObject obj)
                return graph;

            var children = new List<SchemaGraph>();
            responseChildren.Add(graph, children);
            CheckResource(obj);
            graph._writeOnly = obj["writeOnly"]?.GetValue<bool>() == true;
            graph._unique = obj["uniqueItems"]?.GetValue<bool>() == true;
            graph._conditional = obj.ContainsKey("if");
            foreach (var (key, value) in obj)
            {
                switch (key)
                {
                    case "$anchor" or "$dynamicRef" or "$dynamicAnchor" or "$recursiveRef" or "$recursiveAnchor" or "$vocabulary":
                        throw Unsupported("Use local schema pointers without resource rebasing, dynamic references or custom vocabularies.");
                    case "$ref":
                        var referenced = VisitChild(ResolveSchemaTarget(value!.GetValue<JsonElement>()));
                        graph._inPlace.Add(referenced);
                        (graph._composed ??= []).Add(referenced);
                        break;
                    case "properties":
                        foreach (var (name, property) in value!.AsObject())
                            graph._properties.Add(name, VisitChild(property));
                        break;
                    case "dependentSchemas":
                        graph._dependencies = value!.AsObject().ToDictionary(p => p.Key, p => VisitChild(p.Value), StringComparer.Ordinal);
                        break;
                    case "patternProperties":
                        foreach (var (pattern, child) in value!.AsObject())
                        {
                            if (pattern.Length > 1024)
                                throw Limit();

                            // Match property names with the same JSON Schema regex semantics as validation.
                            var matcher = JsonSchemaEvaluator.Compile(new JsonObject { ["pattern"] = pattern }.ToJsonString(), OpenApiDocumentRules.EvaluatorOptions);
                            (graph._patterns ??= []).Add((matcher, VisitChild(child)));
                        }
                        break;
                    case "prefixItems":
                        graph._prefixItems.AddRange(value!.AsArray().Select(VisitChild));
                        break;
                    case "allOf" or "oneOf" or "anyOf":
                        var branches = value!.AsArray().Select(VisitChild).ToList();
                        graph._inPlace.AddRange(branches);
                        if (key == "allOf")
                            (graph._composed ??= []).AddRange(branches);
                        else
                            (graph._alternatives ??= []).Add(branches);
                        break;
                    case "not":
                        // Validate the operand in place, but it contributes no response annotations.
                        graph._inPlace.Add(Visit(value, depth + 1));
                        break;
                    case "if" or "then" or "else" when graph._conditional:
                        graph._inPlace.Add(VisitChild(value));
                        break;
                    case "items" or "unevaluatedItems":
                        var itemSchema = VisitChild(value);
                        if (key == "items" || graph._items is null)
                            graph._items = itemSchema;
                        break;
                    case "contains":
                        graph._contains = VisitChild(value);
                        break;
                    case "additionalProperties":
                        graph._additionalProperties = VisitChild(value);
                        break;
                    case "propertyNames":
                        graph._propertyNames = VisitChild(value);
                        break;
                    case "unevaluatedProperties":
                        graph._unevaluatedProperties = VisitChild(value);
                        break;
                    case "enum" or "required":
                        graph._weight += value!.AsArray().Count;
                        break;
                    case "pattern" when value!.GetValue<string>().Length > 1024:
                        throw Limit();
                }
            }

            graph._weight += obj.Count;
            graph._required = obj["required"] as JsonArray;
            graph._dependentRequired = obj["dependentRequired"] as JsonObject;
            if (graph._conditional && obj["then"] is { } thenBranch && obj["else"] is { } elseBranch)
                (graph._alternatives ??= []).Add([visited[thenBranch], visited[elseBranch]]);

            return graph;

            SchemaGraph VisitChild(JsonNode? child)
            {
                var result = Visit(child, depth + 1);
                children.Add(result);

                return result;
            }
        }
    }

    void CheckCycles(HashSet<SchemaGraph> stack, ref int remaining)
    {
        if (_ready)
            return;
        if (!stack.Add(this))
            throw Unsupported("A recursive reference must descend into a property or array element.");
        if (--remaining < 0 || stack.Count > 64)
            throw Limit();

        foreach (var child in _inPlace)
            child.CheckCycles(stack, ref remaining);

        if (_dependencies is not null)
        {
            foreach (var child in _dependencies.Values)
                child.CheckCycles(stack, ref remaining);
        }

        _writeOnly |= _composed?.Any(child => child._writeOnly) == true ||
                      _alternatives?.Any(branches => branches.Count > 0 && branches.All(child => child._writeOnly)) == true;
        stack.Remove(this);
        _ready = true;
    }

    // A property is unconditionally required or write-only only if every alternative agrees.
    void CheckWriteOnly(bool hasDependencies, ref int remaining)
    {
        var required = Required([], ref remaining);
        // A dependency can introduce a trigger in another branch of the same schema.
        while (hasDependencies && required.Count > 0)
        {
            var expanded = Required(required, ref remaining);
            if (expanded.Count == required.Count)
                break;

            required = expanded;
        }

        foreach (var name in required)
        {
            if (IsWriteOnly(name, required, ref remaining, out _))
                throw Unsupported("Publish a response-specific schema without required write-only properties.");
        }
    }

    HashSet<string> Required(HashSet<string> triggers, ref int remaining)
    {
        if ((remaining -= 1 + (_required?.Count ?? 0) + (_dependentRequired?.Count ?? 0) + (_dependencies?.Count ?? 0)) < 0)
            throw Limit();

        var required = _required?.Select(name => name!.GetValue<string>()).ToHashSet() ?? [];
        foreach (var child in _composed ?? [])
            required.UnionWith(child.Required(triggers, ref remaining));

        foreach (var branches in _alternatives ?? [])
        {
            var common = branches[0].Required(triggers, ref remaining);
            for (var i = 1; i < branches.Count; i++)
                common.IntersectWith(branches[i].Required(triggers, ref remaining));

            required.UnionWith(common);
        }

        if (_dependentRequired is not null)
        {
            foreach (var (trigger, names) in _dependentRequired)
            {
                if (!triggers.Contains(trigger))
                    continue;
                if ((remaining -= names!.AsArray().Count) < 0)
                    throw Limit();

                required.UnionWith(names.AsArray().Select(name => name!.GetValue<string>()));
            }
        }

        if (_dependencies is not null)
        {
            foreach (var (trigger, child) in _dependencies)
            {
                if (triggers.Contains(trigger))
                    required.UnionWith(child.Required(triggers, ref remaining));
            }
        }

        return required;
    }

    bool IsWriteOnly(string name, HashSet<string> required, ref int remaining, out bool evaluated)
    {
        if ((remaining -= 1 + (_patterns?.Count ?? 0) + (_dependencies?.Count ?? 0)) < 0)
            throw Limit();

        var schemas = new PropertySchemas(this, name, prepaid: true);
        var schema = schemas.First(ref remaining);
        evaluated = schema is not null;
        while (schema is not null)
        {
            if (schema._writeOnly)
                return true;

            schema = schemas.NextMatchingPattern(ref remaining);
        }

        foreach (var child in _composed ?? [])
        {
            if (child.IsWriteOnly(name, required, ref remaining, out var matched))
                return true;

            evaluated |= matched;
        }

        if (_dependencies is not null)
        {
            foreach (var (trigger, child) in _dependencies)
            {
                if (child.IsWriteOnly(name, required, ref remaining, out var matched) && required.Contains(trigger))
                    return true;

                evaluated |= matched;
            }
        }

        foreach (var branches in _alternatives ?? [])
        {
            var all = true;
            foreach (var branch in branches)
            {
                all &= branch.IsWriteOnly(name, required, ref remaining, out var matched);
                evaluated |= matched;
            }

            if (all)
                return true;
        }

        // Conditional schemas may also evaluate the property. Only reject an unconditional conflict.
        evaluated |= _conditional;
        if (evaluated || _unevaluatedProperties is null)
            return false;

        evaluated = true;

        return _unevaluatedProperties._writeOnly;
    }

    struct PropertySchemas(SchemaGraph graph, string? name, bool prepaid)
    {
        byte[]? _encodedName;
        int _index;

        public SchemaGraph? First(ref int remaining)
        {
            if (name is not null && graph._properties.TryGetValue(name, out var property))
                return property;

            return NextMatchingPattern(ref remaining) ?? graph._additionalProperties;
        }

        public SchemaGraph? NextMatchingPattern(ref int remaining)
        {
            if (graph._patterns is null)
                return null;

            _encodedName ??= JsonSerializer.SerializeToUtf8Bytes(name);
            while (_index < graph._patterns.Count)
            {
                if (!prepaid && --remaining < 0)
                    throw Limit();

                var (pattern, schema) = graph._patterns[_index++];
                if (pattern.Evaluate(_encodedName))
                    return schema;
            }

            return null;
        }
    }

    // Charge every possible branch before synchronous evaluation, including failed alternatives.
    // Never follow an in-place cycle or expand a recursive schema into a tree.
    internal void Charge(JsonElement instance, ref int remaining, int depth = 0)
    {
        if ((remaining -= _weight) < 0 || depth > 192)
            throw Limit();

        foreach (var same in _inPlace)
            same.Charge(instance, ref remaining, depth + 1);

        if (instance.ValueKind == JsonValueKind.Array)
        {
            if (_unique && instance.GetArrayLength() > 2048)
                throw Limit();

            var index = 0;
            foreach (var item in instance.EnumerateArray())
            {
                if (--remaining < 0)
                    throw Limit();
                var schema = index < _prefixItems.Count ? _prefixItems[index] : _items;
                schema?.Charge(item, ref remaining, depth + 1);
                _contains?.Charge(item, ref remaining, depth + 1);
                index++;
            }
        }
        else if (instance.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in instance.EnumerateObject())
            {
                if (--remaining < 0)
                    throw Limit();

                var name = _dependencies is not null || _properties.Count > 0 || _patterns is not null ? property.Name : null;
                if (name is not null && _dependencies is not null && _dependencies.TryGetValue(name, out var dependent))
                    dependent.Charge(instance, ref remaining, depth + 1);

                var schemas = new PropertySchemas(this, name, prepaid: false);
                var schema = schemas.First(ref remaining) ?? _unevaluatedProperties;
                while (schema is not null)
                {
                    schema.Charge(property.Value, ref remaining, depth + 1);
                    schema = schemas.NextMatchingPattern(ref remaining);
                }

                // Property names are scalar strings, regardless of the value's structure.
                _propertyNames?.Charge(default, ref remaining, depth + 1);
            }
        }
    }
}