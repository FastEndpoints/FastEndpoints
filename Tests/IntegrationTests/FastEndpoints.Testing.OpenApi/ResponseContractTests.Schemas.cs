using System.Text;

namespace OpenApi;

public sealed partial class ResponseContractTests
{
    [Fact]
    public async Task concurrent_first_use_of_the_published_schema_is_isolated_by_document()
    {
        var snapshot = await File.ReadAllTextAsync("release-1.json");
        const string path = "/api/admin/login/ver1";
        using var first = await Client(snapshot, request => Json(request.RequestUri!.Query == "?bad" ? """{"jwtToken":1}""" : """{"jwtToken":"ok"}"""));
        using var second = await Client(Orders, _ => Json("""{"jwtToken":1}""", 201));

        await Task.WhenAll(Enumerable.Range(0, 48).Select(i => Task.Run(async () =>
        {
            if (i % 2 == 0)
            {
                var error = await Fails(() => first.PostAsync(path + "?bad", null), SchemaViolation);
                error.Violations.ShouldContain(v => v.Pointer == "/jwtToken" && v.Keyword == "type");
            }
            else
            {
                using var valid = await first.PostAsync(path, null);
                valid.IsSuccessStatusCode.ShouldBeTrue();
            }
        }))).WaitAsync(TimeSpan.FromSeconds(15));
        var other = await Fails(() => second.PostAsync(path, null), SchemaViolation);
        other.Violations.ShouldContain(v => v.Pointer == "/id" && v.Keyword == "required");
    }

    [Theory]
    [InlineData("""{"type":"integer","then":{"required":["id"],"properties":{"id":{"writeOnly":true}}},"else":false}""", "1", "false")]
    [InlineData("""{"required":["id"],"patternProperties":{"^id$":{"type":"integer"}},"additionalProperties":{"writeOnly":true}}""", """{"id":1}""", "{}")]
    [InlineData("""{"required":["id"],"allOf":[{"properties":{"id":{}}}],"unevaluatedProperties":{"writeOnly":true}}""", """{"id":1}""", "{}")]
    [InlineData("""{"dependentRequired":{"id":["password"]},"properties":{"password":{"writeOnly":true}}}""", "{}", """{"id":1}""")]
    [InlineData("""{"properties":{"password":{"writeOnly":true}},"if":{"required":["email"]},"then":{"required":["password"]},"else":{"required":["username"]}}""",
                """{"username":"test"}""", """{"email":"test@example.org"}""")]
    [InlineData("""{"properties":{"password":{"writeOnly":true}},"if":{"required":["id"]},"then":{"required":["password"]}}""", "{}", """{"id":1}""")]
    [InlineData("""{"type":["integer","null"]}""", "null", "\"1\"")]
    [InlineData("""{"minimum":9007199254740993}""", "9007199254740993", "9007199254740992")]
    [InlineData("""{"exclusiveMaximum":0.1234567890123456789012345678}""", "0.1234567890123456789012345677", "0.1234567890123456789012345678")]
    [InlineData("""{"type":"array","items":{"enum":[1,2]}}""", "[1]", "[\"1\"]")]
    [InlineData("""{"additionalProperties":{"additionalProperties":{"pattern":"^a"}}}""", """{"x":{"y":"abc"}}""", """{"x":{"y":"bac"}}""")]
    [InlineData("""{"properties":{"a":{"type":["string","null"]}},"required":["a"],"additionalProperties":false}""", """{"a":null}""", "{}")]
    [InlineData("""{"allOf":[{"type":"object"},{"additionalProperties":false}]}""", "{}", """{"extra":1}""")]
    [InlineData("""{"oneOf":[{"type":"integer"},{"type":"number"}]}""", "1.5", "1")]
    [InlineData("""{"oneOf":[{"type":"integer"},{"type":"boolean"}]}""", "true", "null")]
    [InlineData("""{"oneOf":[{"properties":{"password":{"writeOnly":true}},"maxProperties":0},{"required":["password"]}]}""", "{}", """{"name":1}""")]
    [InlineData("""{"type":"string","format":"email","readOnly":true,"examples":[{"$ref":"https://invalid.invalid"}]}""", "\"not an email\"", "false")]
    [InlineData("""{"required":["id"],"properties":{"id":{"anyOf":[{"type":"integer","writeOnly":true},{"type":"null"}]}}}""", """{"id":null}""", "{}")]
    [InlineData("""{"$ref":"#/components/schemas/Order/allOf/0"}""", "1", "\"1\"", """{"allOf":[{"type":"integer"}]}""")]
    public async Task checks_json_without_coercion(string schema, string good, string bad, string orderSchema = "{}")
    {
        using var client = await Client(Document(schema, orderSchema), req => Json(req.RequestUri!.Query.Length == 0 ? good : bad));
        await Fails(() => client.GetAsync("/?bad"), SchemaViolation);
        (await client.GetStringAsync("/")).ShouldBe(good);
    }

    const string ConditionalCredentials = """
                                          {
                                            "type": "object",
                                            "properties": {
                                              "email": { "type": "string" },
                                              "username": { "type": "string" },
                                              "password": { "type": "string", "writeOnly": true }
                                            },
                                            "if": { "required": ["email"] },
                                            "then": { "required": ["email", "password"] },
                                            "else": { "required": ["username", "password"] }
                                          }
                                          """;

    [Theory]
    [InlineData("""{"$ref":"https://invalid.invalid/schema"}""")]
    [InlineData("""{"$ref":"file:///secret"}""")]
    [InlineData("""{"$ref":"#/components/schemas/Missing"}""")]
    [InlineData("""{"$id":"relative"}""")]
    [InlineData("""{"$dynamicRef":"#anchor"}""")]
    [InlineData("""{"items":{},"unevaluatedItems":{"$dynamicRef":"#anchor"}}""")]
    [InlineData("""{"$schema":"urn:unknown"}""")]
    [InlineData("""{"$vocabulary":{"urn:unknown":true}}""")]
    [InlineData("""{"required":["password"],"properties":{"password":{"writeOnly":true}}}""")]
    [InlineData("""{"required":["password"],"properties":{"password":{"allOf":[{"type":"string","writeOnly":true}]}}}""")]
    [InlineData("""{"required":["password"],"allOf":[{"properties":{"password":{"writeOnly":true}}}]}""")]
    [InlineData("""{"allOf":[{"properties":{"password":{"writeOnly":true}}},{"required":["password"]}]}""")]
    [InlineData("""{"required":["password"],"properties":{"password":{"oneOf":[{"type":"string","writeOnly":true},{"type":"null","writeOnly":true}]}}}""")]
    [InlineData("""{"required":["password"],"patternProperties":{"^pass":{"writeOnly":true}}}""")]
    [InlineData("""{"required":["password"],"properties":{"password":{}},"patternProperties":{"^pass":{},"word$":{"writeOnly":true}}}""")]
    [InlineData("""{"required":["password"],"additionalProperties":{"writeOnly":true}}""")]
    [InlineData("""{"required":["password"],"allOf":[{"patternProperties":{"word$":{"writeOnly":true}}}]}""")]
    [InlineData("""{"required":["password"],"unevaluatedProperties":{"writeOnly":true}}""")]
    [InlineData("""{"required":["id"],"dependentRequired":{"id":["password"]},"properties":{"password":{"writeOnly":true}}}""")]
    [InlineData("""{"required":["id"],"dependentSchemas":{"id":{"required":["password"]}},"properties":{"password":{"writeOnly":true}}}""")]
    [InlineData("""{"required":["id"],"allOf":[{"dependentRequired":{"id":["key"],"key":["id","password"]}}],"properties":{"password":{"writeOnly":true}}}""")]
    [InlineData("""{"required":["id"],"dependentSchemas":{"id":{"properties":{"id":{"writeOnly":true}}}}}""")]
    [InlineData("""{"type":42}""")]
    [InlineData("""{"properties":{"id":{"minimum":"3"}}}""")]
    [InlineData("""{"required":["password"],"anyOf":[{"properties":{"password":{"writeOnly":true}}}]}""")]
    [InlineData("""{"properties":{"password":{"writeOnly":true}},"oneOf":[{"required":["password"]},{"required":["password","id"]}]}""")]
    [InlineData(ConditionalCredentials, """{"email":"test@example.org","password":"sample"}""")]
    [InlineData(ConditionalCredentials, """{"username":"test","password":"sample"}""")]
    [InlineData(ConditionalCredentials, """{"email":"test@example.org"}""")]
    public async Task refuses_uncheckable_schemas(string schema, string body = "{}")
    {
        using var client = await Client(Document(schema), _ => Json(body));
        await Fails(() => client.GetAsync("/"), UnsupportedContract);
    }

    [Theory]
    [InlineData("""{"properties":{"next":{"$ref":"#/components/schemas/a~1b~0"}}}""", SchemaViolation)]
    [InlineData("""{"if":{"required":["next"]},"then":{"properties":{"next":{"$ref":"#/components/schemas/a~1b~0"}}},"else":true}""", SchemaViolation)]
    [InlineData("""{"properties":{"next":{"$ref":"#/components/schemas/a~1b~0"}},"additionalProperties":{"$ref":"#/components/schemas/a~1b~0"}}""", SchemaViolation)]
    [InlineData("""{"properties":{"next":{"$ref":"#/components/schemas/a~1b~0"}},"propertyNames":{"$ref":"#/components/schemas/a~1b~0"}}""", SchemaViolation)]
    [InlineData("""{"$ref":"#/components/schemas/a~1b~0"}""", UnsupportedContract)]
    [InlineData("""{"not":{"not":{"$ref":"#/components/schemas/a~1b~0"}}}""", UnsupportedContract)]
    [InlineData("""{"anyOf":[{"properties":{"next":{"$ref":"#/components/schemas/a~1b~0"}}},{"properties":{"next":{"$ref":"#/components/schemas/a~1b~0"}}}]}""", LimitExceeded)]
    public async Task resolves_local_refs_by_kind_and_bounds_recursive_branches(string component, ResponseContractFailure failure)
    {
        var document = """
            {"openapi":"3.2.0","paths":{"/":{"get":{"responses":{"200":{"$ref":"#/components/responses/ok"}}}}},
             "components":{"responses":{"ok":{"content":{"application/json":{"$ref":"#/components/mediaTypes/json"}}}},
             "mediaTypes":{"json":{"schema":{"$ref":"#/components/schemas/a~1b~0","required":["id"]}}},
             "schemas":{"a/b~":COMPONENT}}}
            """.Replace("COMPONENT", component);
        var nested = Enumerable.Range(0, 20).Aggregate("{}", (s, _) => "{\"next\":" + s + "}");
        using var client = await Client(document, req => Json(req.RequestUri!.Query.Length == 0 ? nested : """{"id":1,"next":{}}"""));
        await Fails(() => client.GetAsync("/"), failure);
        if (failure == SchemaViolation)
            (await client.GetStringAsync("/?valid")).ShouldContain("next");
    }

    [Fact]
    public async Task errors_redact_dynamic_names_values_and_transport_metadata()
    {
        const string secret = "canaryABC";
        var schema = """{"additionalProperties":{"type":"integer"}}""";
        var body = "{" + string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"{secret}{i}\":\"{secret}\"")) + "}";
        using var client = await Client(Document(schema).Replace("\"/\"", "\"/{id}\""), _ => Json(body, 200));
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + secret);
        var ex = await Fails(() => client.GetAsync("/" + secret + "?token=" + secret), SchemaViolation);
        ex.ToString().ShouldNotContain(secret);
        ex.Violations.Count.ShouldBe(10);
        ex.Violations.ShouldAllBe(v => v.Pointer == "/*");
        ex.Message.ShouldContain("[truncated]");
        Encoding.UTF8.GetByteCount(ex.Message).ShouldBeLessThanOrEqualTo(4096);
        ex.InnerException.ShouldBeNull();
    }

    [Theory]
    [InlineData(4093, "maxItems", "constraint failed", false)]
    [InlineData(4094, "schema", "value failed validation", true)]
    public async Task schema_failures_skip_details_only_above_the_collection_limit(int count, string keyword, string detail, bool truncated)
    {
        // The schema costs three units plus one per item, putting these cases at 4096 and 4097.
        var body = "[" + string.Join(',', Enumerable.Repeat("0", count)) + "]";
        using var client = await Client(Document("""{"type":"array","maxItems":0}"""), _ => Json(body), limit: 16384);
        var error = await Fails(() => client.GetAsync("/"), SchemaViolation);

        error.Violations.Single().ShouldBe(new("", keyword, detail));
        error.Message.Contains("[truncated]").ShouldBe(truncated);
    }

    [Theory]
    [InlineData("""{"$schema":"urn:unknown","properties":{"id":{"type":"integer"}}}""")]
    [InlineData("""{"$id":"https://example.org/schema","properties":{"id":{"type":"integer"}}}""")]
    public async Task nested_references_respect_the_containing_schema(string component)
    {
        var document = Document("""{"$ref":"#/components/schemas/Order/properties/id"}""", component);
        using var client = await Client(document, _ => Json("1"));
        await Fails(() => client.GetAsync("/"), UnsupportedContract);
    }

    [Theory]
    [InlineData("""{"required":["password"],"properties":{"password":{"$ref":"#/components/schemas/Order/properties/password"}}}""")]
    [InlineData("""{"required":["password"],"$ref":"#/components/schemas/Order"}""")]
    public async Task required_properties_respect_referenced_write_only_annotations(string schema)
    {
        var document = Document(schema, """{"properties":{"password":{"writeOnly":true}}}""");
        using var client = await Client(document, _ => Json("""{"password":"secret"}"""));
        await Fails(() => client.GetAsync("/"), UnsupportedContract);
    }

    const string Credentials = """{"type":"object","required":["password"],"properties":{"password":{"writeOnly":true}}}""";

    [Theory]
    [InlineData(Credentials)]
    [InlineData("""{"$ref":"#/components/schemas/Order"}""")]
    public async Task not_can_exclude_a_schema_with_a_required_write_only_property(string operand)
    {
        var document = Document($$"""{"type":"object","not":{{operand}} }""", Credentials);
        using var client = await Client(document, req => Json(req.RequestUri!.Query.Length == 0 ? """{"id":42}""" : """{"id":42,"password":"x"}"""));
        (await client.GetStringAsync("/")).ShouldBe("""{"id":42}""");
        var error = await Fails(() => client.GetAsync("/?bad"), SchemaViolation);
        error.Violations.ShouldContain(v => v.Keyword == "not");
    }

    [Theory]
    [InlineData("""{"not":{"$ref":"#/components/schemas/Order"},"properties":{"account":{"$ref":"#/components/schemas/Order"}}}""")]
    [InlineData("""{"properties":{"account":{"$ref":"#/components/schemas/Order"}},"not":{"$ref":"#/components/schemas/Order"}}""")]
    public async Task a_component_used_under_not_is_still_checked_as_a_response_property(string schema)
    {
        using var client = await Client(Document(schema, Credentials), _ => Json("{}"));
        await Fails(() => client.GetAsync("/"), UnsupportedContract);
    }

    [Fact]
    public async Task not_preserves_the_depth_limit_for_shared_components()
    {
        const string reference = """{"$ref":"#/components/schemas/Order"}""";
        // The first path reaches depth 65. Visiting account first would cache Order at a shallower depth.
        var schema = $$$"""{"not":{"type":"array","items":{{{Nest(reference)}}}},"properties":{"account":{{{reference}}}}}""";
        using var client = await Client(Document(schema, Nest("{}")), _ => Json("{}"));
        await Fails(() => client.GetAsync("/"), LimitExceeded);

        static string Nest(string schema) => Enumerable.Range(0, 31).Aggregate(schema, (child, _) => "{\"items\":" + child + "}");
    }

    [Theory]
    [InlineData("""{"not":{"type":"array","uniqueItems":true}}""", """{"ids":ARRAY}""", "ARRAY")]
    [InlineData("""{"prefixItems":[{},{"uniqueItems":true}],"items":{"uniqueItems":true}}""", "[ARRAY]", "[[],ARRAY]")]
    [InlineData("""{"patternProperties":{"^tags$":{"uniqueItems":true}}}""", """{"ids":ARRAY}""", """{"tags":ARRAY}""")]
    [InlineData("""{"properties":{"tags":{}},"patternProperties":{"s$":{},"^tag":{"uniqueItems":true}}}""", """{"ids":ARRAY}""", """{"tags":ARRAY}""")]
    [InlineData("""{"patternProperties":{"^ids$":{}},"additionalProperties":{"uniqueItems":true},"unevaluatedProperties":{}}""", """{"ids":ARRAY}""", """{"tags":ARRAY}""")]
    [InlineData("""{"properties":{"ids":{}},"unevaluatedProperties":{"uniqueItems":true}}""", """{"ids":ARRAY}""", """{"tags":ARRAY}""")]
    [InlineData("""{"prefixItems":[{}],"unevaluatedItems":{"uniqueItems":true}}""", "[ARRAY]", "[[],ARRAY]")]
    [InlineData("""{"prefixItems":[{"uniqueItems":true}],"items":{},"unevaluatedItems":{"uniqueItems":true}}""", "[[],ARRAY]", "[ARRAY]")]
    [InlineData("""{"prefixItems":[{"uniqueItems":true}],"unevaluatedItems":{"uniqueItems":true},"items":{}}""", "[[],ARRAY]", "[ARRAY]")]
    [InlineData("""{"dependentSchemas":{"tags":{"properties":{"ids":{"uniqueItems":true}}}}}""", """{"ids":ARRAY}""", """{"ids":ARRAY,"tags":true}""")]
    public async Task only_applicable_subschemas_count_towards_the_validation_limit(string schema, string good, string bad)
    {
        var array = "[" + string.Join(',', Enumerable.Range(0, 2049)) + "]";
        using var client = await Client(Document(schema), req => Json((req.RequestUri!.Query.Length == 0 ? good : bad).Replace("ARRAY", array)), limit: 16384);
        (await client.GetStringAsync("/")).ShouldBe(good.Replace("ARRAY", array));
        await Fails(() => client.GetAsync("/?bad"), LimitExceeded);
    }

    [Theory]
    [InlineData("""{"dependentSchemas":{"required":{"additionalProperties":{"type":"integer"}}}}""", """{"required":1,"private-key":"bad"}""", "/*")]
    [InlineData("""{"patternProperties":{"additionalProperties":{"properties":{"id":{"type":"integer"}}}}}""", """{"private-key-additionalProperties":{"id":"bad"}}""", "/*/id")]
    public async Task schema_member_names_are_not_keywords(string schema, string body, string pointer)
    {
        using var client = await Client(Document(schema), _ => Json(body));
        var error = await Fails(() => client.GetAsync("/"), SchemaViolation);
        error.ToString().ShouldNotContain("private-key");
        error.Violations.ShouldNotContain(v => v.Keyword == "required");
        error.Violations.ShouldContain(v => v.Pointer == pointer && v.Keyword == "type");
    }

    [Theory]
    [InlineData("#/components/schemas/Order/properties/required")]
    [InlineData("#/components/%73chemas/Order/properties/required")]
    public async Task referenced_property_names_are_not_reported_as_failed_keywords(string pointer)
    {
        var document = Document($$"""{"$ref":"{{pointer}}"}""", """{"properties":{"required":{"type":"integer"}}}""");
        using var client = await Client(document, req => Json(req.RequestUri!.Query.Length == 0 ? "1" : "false"));
        (await client.GetStringAsync("/")).ShouldBe("1");
        var error = await Fails(() => client.GetAsync("/?bad"), SchemaViolation);
        error.Violations.Single().ShouldBe(new("", "type", "expected integer, received boolean"));
    }

    [Theory]
    [InlineData("""{"propertyNames":{"type":"integer"}}""", """{"private-key":1}""", "string")]
    [InlineData("""{"properties":{"propertyNames":{"type":"integer"}}}""", """{"propertyNames":false}""", "boolean")]
    public async Task type_errors_describe_the_value_being_checked(string schema, string body, string actual)
    {
        using var client = await Client(Document(schema), _ => Json(body));
        var error = await Fails(() => client.GetAsync("/"), SchemaViolation);
        error.ToString().ShouldNotContain("private-key");
        error.Violations.ShouldContain(v => v.Detail == "expected integer, received " + actual);
    }
}