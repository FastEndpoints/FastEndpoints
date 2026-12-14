using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FastEndpoints;
using FastEndpoints.OpenApi;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;

namespace OpenApi;

public class OperationSchemaHelpersTests : TestBase<Fixture>
{
    readonly JsonSerializerOptions _jsonSerializerOptions;

    public OperationSchemaHelpersTests(Fixture app)
    {
        _jsonSerializerOptions = app.Services.GetRequiredService<IOptions<JsonSerializerOptions>>().Value;
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void retargeted_references_preserve_null_examples_and_clone_values(bool nullFirst)
    {
        var example = new JsonObject { ["city"] = "Berlin" };
        var source = new OpenApiSchemaReference("Original")
        {
            Description = "Property summary",
            Examples = nullFirst ? [null!, example] : [example, null!]
        };

        var retargeted = source.RetargetTo("Variant");

        retargeted.GetReferenceId().ShouldBe("Variant");
        retargeted.Reference.Description.ShouldBe("Property summary");
        retargeted.Reference.Examples.ShouldNotBeSameAs(source.Reference.Examples);
        retargeted.Reference.Examples!.Count.ShouldBe(2);
        retargeted.Reference.Examples[nullFirst ? 0 : 1].ShouldBeNull();
        var cloned = retargeted.Reference.Examples[nullFirst ? 1 : 0];
        cloned.ShouldNotBeSameAs(example);
        cloned["city"] = "Paris";
        example["city"]!.GetValue<string>().ShouldBe("Berlin");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void concrete_reference_annotations_preserve_null_examples(bool nullExample)
    {
        var source = new OpenApiSchemaReference("Original")
        {
            Description = "Property summary",
            Examples = [nullExample ? null! : new JsonObject { ["city"] = "Berlin" }, new JsonObject { ["city"] = "Rome" }]
        };
        var concrete = new OpenApiSchema { Examples = [JsonValue.Create("component example")!] };

        concrete.KeepReferenceAnnotations(source);

        concrete.Description.ShouldBe("Property summary");
        concrete.Examples.ShouldNotBeSameAs(source.Reference.Examples);
        concrete.Examples!.Count.ShouldBe(2);
        using var writer = new StringWriter();
        concrete.SerializeAsV31(new OpenApiJsonWriter(writer));
        var json = JsonNode.Parse(writer.ToString())!;
        json.AsObject().ContainsKey("example").ShouldBeFalse();
        json["examples"]!.ToJsonString().ShouldBe(nullExample
                                                    ? """[null,{"city":"Rome"}]"""
                                                    : """[{"city":"Berlin"},{"city":"Rome"}]""");

        if (nullExample)
            concrete.Examples[0].ShouldBeNull();
        else
        {
            concrete.Examples[0].ShouldNotBeSameAs(source.Reference.Examples![0]);
            concrete.Examples[0]["city"] = "Paris";
            source.Reference.Examples![0]["city"]!.GetValue<string>().ShouldBe("Berlin");
        }

        concrete.Examples[1].ShouldNotBeSameAs(source.Reference.Examples![1]);
        concrete.Examples[1]["city"] = "Milan";
        source.Reference.Examples[1]["city"]!.GetValue<string>().ShouldBe("Rome");
    }

    [Fact]
    public void nullable_array_wrapper_overrides_description_and_keeps_cloned_reference_examples()
    {
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Tags"] = new OpenApiSchema { Type = JsonSchemaType.Array }
                }
            }
        };
        var reference = new OpenApiSchemaReference("Tags", document)
        {
            Description = "Reference summary",
            Examples = [new JsonArray("original")]
        };
        var wrapper = new OpenApiSchema
        {
            Description = "Wrapper summary",
            OneOf = [new OpenApiSchema { Type = JsonSchemaType.Null }, reference]
        };

        var normalized = DocumentSchemaNormalizer.RemoveBareNullOneOfOptions(wrapper).ShouldBeOfType<OpenApiSchema>();

        normalized.Description.ShouldBe("Wrapper summary");
        normalized.Examples.ShouldNotBeSameAs(reference.Reference.Examples);
        var example = normalized.Examples!.ShouldHaveSingleItem();
        example[0]!.GetValue<string>().ShouldBe("original");
        example[0] = "changed";
        reference.Reference.Examples![0][0]!.GetValue<string>().ShouldBe("original");
    }

    [Fact]
    public void schema_examples_serialize_as_an_array_in_v31_and_as_a_single_example_in_v30()
    {
        var schema = new OpenApiSchema { Examples = [new JsonObject { ["city"] = "Berlin" }] };
        using var v31Writer = new StringWriter();
        schema.SerializeAsV31(new OpenApiJsonWriter(v31Writer));
        var v31 = JsonNode.Parse(v31Writer.ToString())!;
        v31.AsObject().ContainsKey("example").ShouldBeFalse();
        v31["examples"]!.AsArray().Count.ShouldBe(1);
        v31["examples"]![0]!["city"]!.GetValue<string>().ShouldBe("Berlin");

        using var v30Writer = new StringWriter();
        schema.SerializeAsV3(new OpenApiJsonWriter(v30Writer));
        var v30 = JsonNode.Parse(v30Writer.ToString())!;
        v30.AsObject().ContainsKey("examples").ShouldBeFalse();
        v30["example"]!["city"]!.GetValue<string>().ShouldBe("Berlin");
    }

    [Fact]
    public void schema_visitor_materializes_nested_descriptions_without_following_references()
    {
        var descendants = Enumerable.Range(0, 9)
                                    .Select(i => new OpenApiSchema
                                    {
                                        Description = "Type summary",
                                        Metadata = new Dictionary<string, object> { ["x-ref-description"] = $"Property {i}" }
                                    })
                                    .ToArray();
        var target = new OpenApiSchema
        {
            Description = "Target type summary",
            Metadata = new Dictionary<string, object> { ["x-ref-description"] = "Target property summary" }
        };
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema> { ["Target"] = target }
            }
        };
        var reference = new OpenApiSchemaReference("Target", document);
        reference.ResolveSchema().ShouldBeSameAs(target);
        var root = new OpenApiSchema
        {
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["child"] = new OpenApiSchema
                {
                    Properties = new Dictionary<string, IOpenApiSchema> { ["nested"] = descendants[0] }
                },
                ["reference"] = reference,
                ["invalid"] = new OpenApiSchema
                {
                    Description = "Original summary",
                    Metadata = new Dictionary<string, object> { ["x-ref-description"] = 42 }
                }
            },
            Items = descendants[1],
            AdditionalProperties = descendants[2],
            Not = descendants[3],
            AllOf = [descendants[4]],
            OneOf = [descendants[5]],
            AnyOf = [descendants[6]],
            PatternProperties = new Dictionary<string, IOpenApiSchema> { ["^child"] = descendants[7] },
            Definitions = new Dictionary<string, IOpenApiSchema> { ["definition"] = descendants[8] },
            Discriminator = new()
            {
                Mapping = new Dictionary<string, OpenApiSchemaReference> { ["target"] = reference }
            }
        };
        var visited = new List<IOpenApiSchema?>();

        OpenApiSchemaTraversal.Visit(root, nested =>
        {
            visited.Add(nested);

            if (nested is OpenApiSchema concrete &&
                concrete.Metadata?.TryGetValue("x-ref-description", out var description) == true &&
                description is string propertySummary)
                concrete.Description = propertySummary;
        });

        root.Description.ShouldBeNull();
        for (var i = 0; i < descendants.Length; i++)
        {
            descendants[i].Description.ShouldBe($"Property {i}");
            visited.Count(schema => ReferenceEquals(schema, descendants[i])).ShouldBe(1);
        }
        visited.Count(schema => ReferenceEquals(schema, reference)).ShouldBe(2);
        visited.ShouldNotContain(target);
        target.Description.ShouldBe("Target type summary");
        root.Properties["invalid"].Description.ShouldBe("Original summary");
        root.Properties["reference"].ShouldBeSameAs(reference);
        root.Discriminator.Mapping["target"].ShouldBeSameAs(reference);
    }

    [Fact]
    public void schema_reference_collector_follows_components_and_nested_schema_members()
    {
        var document = new OpenApiDocument
        {
            Paths = new()
            {
                ["/collector"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Post] = new()
                        {
                            RequestBody = new OpenApiRequestBodyReference("ReusableRequest", null),
                            Responses = new()
                            {
                                ["200"] = new OpenApiResponseReference("ReusableResponse", null)
                            }
                        }
                    }
                }
            },
            Components = new()
            {
                RequestBodies = new Dictionary<string, IOpenApiRequestBody>
                {
                    ["ReusableRequest"] = new OpenApiRequestBody
                    {
                        Content = new Dictionary<string, OpenApiMediaTypeValue>()
                        {
                            ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("RequestRoot") }
                        }
                    }
                },
                Responses = new Dictionary<string, IOpenApiResponse>
                {
                    ["ReusableResponse"] = new OpenApiResponse
                    {
                        Content = new Dictionary<string, OpenApiMediaTypeValue>()
                        {
                            ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("ResponseRoot") }
                        }
                    }
                },
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["RequestRoot"] = new OpenApiSchema
                    {
                        Properties = new Dictionary<string, IOpenApiSchema>
                        {
                            ["child"] = new OpenApiSchemaReference("RequestChild")
                        }
                    },
                    ["RequestChild"] = new OpenApiSchema(),
                    ["ResponseRoot"] = new OpenApiSchema
                    {
                        Not = new OpenApiSchemaReference("ResponseChild")
                    },
                    ["ResponseChild"] = new OpenApiSchema(),
                    ["Unused"] = new OpenApiSchema()
                }
            }
        };

        OpenApiSchemaReferenceCollector.GetReferencedSchemaRefs(document)
                                       .ShouldBe(["RequestRoot", "ResponseRoot", "RequestChild", "ResponseChild"], ignoreOrder: true);
    }

    [Fact]
    public void schema_graph_transformer_rewrites_component_and_operation_schema_references()
    {
        var document = new OpenApiDocument
        {
            Paths = new()
            {
                ["/transformer"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Post] = new()
                        {
                            RequestBody = new OpenApiRequestBody
                            {
                                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                                {
                                    ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("Old") }
                                }
                            }
                        }
                    }
                }
            },
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Root"] = new OpenApiSchema
                    {
                        Properties = new Dictionary<string, IOpenApiSchema>
                        {
                            ["child"] = new OpenApiSchemaReference("Old")
                        }
                    }
                }
            }
        };

        OpenApiSchemaGraphTransformer.TransformDocumentSchemas(
            document,
            schema => schema is OpenApiSchemaReference schemaRef && GetReferenceId(schemaRef) == "Old"
                          ? new OpenApiSchemaReference("New")
                          : schema);

        var operationSchema = document.Paths["/transformer"].Operations![HttpMethod.Post].RequestBody!.Content!["application/json"].Schema;
        var componentSchema = ((OpenApiSchema)document.Components.Schemas["Root"]).Properties!["child"];

        GetReferenceId((OpenApiSchemaReference)operationSchema!).ShouldBe("New");
        GetReferenceId((OpenApiSchemaReference)componentSchema).ShouldBe("New");
    }

    [Fact]
    public void clone_as_concrete_schema_deep_copies_mutable_members()
    {
        IOpenApiSchema schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Required = new HashSet<string> { "name" },
            Examples = [new JsonObject { ["name"] = "original" }],
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["name"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.String,
                    Properties = new Dictionary<string, IOpenApiSchema>
                    {
                        ["nested"] = new OpenApiSchema { Type = JsonSchemaType.String }
                    }
                }
            }
        };

        var original = (OpenApiSchema)schema;
        var clone = schema.CloneAsConcreteSchema()!;

        clone.ShouldNotBeNull();
        clone.ShouldNotBeSameAs(schema);
        clone.Required!.ShouldNotBeSameAs(original.Required);
        clone.Properties!.ShouldNotBeSameAs(original.Properties);
        clone.Examples.ShouldNotBeSameAs(original.Examples);
        clone.Examples![0].ShouldNotBeSameAs(original.Examples![0]);

        clone.Required!.Add("other");
        ((JsonObject)clone.Examples![0])["name"] = "clone";
        ((OpenApiSchema)clone.Properties!["name"]).Properties!.Remove("nested");

        original.Required.ShouldBe(["name"]);
        original.Properties!.Keys.ShouldBe(["name"]);
        ((OpenApiSchema)original.Properties!["name"]).Properties!.Keys.ShouldBe(["nested"]);
        original.Examples![0]["name"]!.GetValue<string>().ShouldBe("original");
    }

    [Fact]
    public void clone_logic_accounts_for_all_mutable_openapi_schema_members()
    {
        var unsupportedMutableMembers = typeof(OpenApiSchema).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                                             .Where(p => p.CanRead && p.CanWrite)
                                                             .Where(p => !IsKnownCloneableOrShareable(p.PropertyType))
                                                             .Select(p => $"{p.Name}: {p.PropertyType.FullName}")
                                                             .ToArray();

        unsupportedMutableMembers.ShouldBeEmpty();

        static bool IsKnownCloneableOrShareable(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;

            if (type.IsValueType || type == typeof(string) || type == typeof(Type) || type == typeof(Uri))
                return true;

            if (typeof(JsonNode).IsAssignableFrom(type) ||
                typeof(IOpenApiSchema).IsAssignableFrom(type) ||
                type == typeof(OpenApiSchema) ||
                type == typeof(OpenApiSchemaReference) ||
                type == typeof(IDictionary<string, IOpenApiSchema>) ||
                type == typeof(IDictionary<string, string>) ||
                type == typeof(IDictionary<string, bool>) ||
                type == typeof(IDictionary<string, JsonNode>) ||
                type == typeof(IDictionary<string, HashSet<string>>) ||
                type == typeof(IDictionary<string, IOpenApiExtension>) ||
                type == typeof(IDictionary<string, object>) ||
                type == typeof(IList<IOpenApiSchema>) ||
                type == typeof(ISet<string>) ||
                type == typeof(IList<JsonNode>) ||
                type == typeof(OpenApiDiscriminator) ||
                type == typeof(OpenApiExternalDocs) ||
                type == typeof(OpenApiXml))
                return true;

            return false;
        }
    }

    [Fact]
    public void json_helpers_return_null_when_serialization_fails()
    {
        var value = new ThrowingSerializableObject();

        value.JsonNodeFromObject(_jsonSerializerOptions).ShouldBeNull();
        value.JsonObjectFromObject(_jsonSerializerOptions).ShouldBeNull();
    }

    [Fact]
    public void route_parameter_policy_conversion_uses_raw_route_name_once()
    {
        var opts = new DocumentOptions { UsePropertyNamingPolicy = true };
        var policy = new PrefixNamingPolicy();

        "RouteId".GetOpenApiRouteParameterName(opts, policy).ShouldBe("x_RouteId");
    }

    [Fact]
    public void response_examples_are_cloned_for_each_media_type()
    {
        var operation = new OpenApiOperation
        {
            Responses = new()
            {
                ["200"] = new OpenApiResponse
                {
                    Content = new Dictionary<string, OpenApiMediaTypeValue>()
                    {
                        ["application/json"] = new OpenApiMediaType(),
                        ["application/problem+json"] = new OpenApiMediaType()
                    }
                }
            }
        };
        var epDef = new EndpointDefinition(typeof(object), typeof(object), typeof(object));
        epDef.Summary(s => s.ResponseExamples[200] = new { name = "ok" });
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.ResponseOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), new SharedContext()],
            culture: null)!;

        transformerType.GetMethod("ApplyExamples", BindingFlags.Instance | BindingFlags.Public)!
                       .Invoke(transformer, [operation, epDef, Array.Empty<object>()]);

        var jsonExample = operation.Responses["200"].Content!["application/json"].Example;
        var problemExample = operation.Responses["200"].Content!["application/problem+json"].Example;

        jsonExample.ShouldNotBeNull();
        problemExample.ShouldNotBeNull();
        problemExample.ShouldNotBeSameAs(jsonExample);
        problemExample.ToJsonString().ShouldBe(jsonExample.ToJsonString());
    }

    [Fact]
    public void promoted_request_wrapper_schemas_are_removed_only_when_unreferenced()
    {
        var document = new OpenApiDocument
        {
            Paths = new()
            {
                ["/promoted"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Post] = new()
                        {
                            RequestBody = new OpenApiRequestBody
                            {
                                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                                {
                                    ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("Body") }
                                }
                            }
                        }
                    }
                },
                ["/still-used"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Post] = new()
                        {
                            RequestBody = new OpenApiRequestBody
                            {
                                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                                {
                                    ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("StillUsedWrapper") }
                                }
                            }
                        }
                    }
                }
            },
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Body"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["PromotedWrapper"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["StillUsedWrapper"] = new OpenApiSchema { Type = JsonSchemaType.Object }
                }
            }
        };
        var sharedCtx = new SharedContext();
        var generation = sharedCtx.For(document);
        generation.PromotedRequestWrapperSchemaRefs.TryAdd("PromotedWrapper", 0);
        generation.PromotedRequestWrapperSchemaRefs.TryAdd("StillUsedWrapper", 0);

        document.RemovePromotedRequestWrapperSchemas(sharedCtx);

        document.Components.Schemas.ContainsKey("PromotedWrapper").ShouldBeFalse();
        document.Components.Schemas.ContainsKey("StillUsedWrapper").ShouldBeTrue();
    }

    [Fact]
    public void request_body_empty_detection_keeps_valid_schema_shapes()
    {
        var nonEmptySchemas = new Dictionary<string, OpenApiSchema>
        {
            ["primitive"] = new() { Type = JsonSchemaType.String },
            ["array"] = new() { Type = JsonSchemaType.Array },
            ["properties"] = new()
            {
                Type = JsonSchemaType.Object,
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["name"] = new OpenApiSchema { Type = JsonSchemaType.String }
                }
            },
            ["additionalProperties"] = new()
            {
                Type = JsonSchemaType.Object,
                AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.Integer }
            },
            ["allOf"] = new()
            {
                AllOf = [new OpenApiSchema { Type = JsonSchemaType.String }]
            },
            ["oneOf"] = new()
            {
                OneOf = [new OpenApiSchema { Type = JsonSchemaType.String }]
            },
            ["anyOf"] = new()
            {
                AnyOf = [new OpenApiSchema { Type = JsonSchemaType.String }]
            }
        };

        foreach (var (name, schema) in nonEmptySchemas)
        {
            CreateOperation(schema).IsRequestBodyEmpty().ShouldBeFalse($"concrete {name} schema should not be empty");
            CreateOperation(ReferenceSchema(name, schema)).IsRequestBodyEmpty().ShouldBeFalse($"referenced {name} schema should not be empty");
        }

        static OpenApiOperation CreateOperation(IOpenApiSchema schema)
            => new()
            {
                RequestBody = new OpenApiRequestBody
                {
                    Content = new Dictionary<string, OpenApiMediaTypeValue>()
                    {
                        ["application/json"] = new OpenApiMediaType() { Schema = schema }
                    }
                }
            };

        static OpenApiSchemaReference ReferenceSchema(string name, OpenApiSchema schema)
        {
            var document = new OpenApiDocument
            {
                Components = new()
                {
                    Schemas = new Dictionary<string, IOpenApiSchema>
                    {
                        [name] = schema
                    }
                }
            };

            return new(name, document);
        }
    }

    [Fact]
    public void request_body_empty_detection_removes_empty_object_schema_shapes()
    {
        CreateOperation(new OpenApiSchema { Type = JsonSchemaType.Object }).IsRequestBodyEmpty().ShouldBeTrue();
        CreateOperation(ReferenceSchema()).IsRequestBodyEmpty().ShouldBeTrue();

        static OpenApiOperation CreateOperation(IOpenApiSchema schema)
            => new()
            {
                RequestBody = new OpenApiRequestBody
                {
                    Content = new Dictionary<string, OpenApiMediaTypeValue>()
                    {
                        ["application/json"] = new OpenApiMediaType() { Schema = schema }
                    }
                }
            };

        static OpenApiSchemaReference ReferenceSchema()
        {
            var document = new OpenApiDocument
            {
                Components = new()
                {
                    Schemas = new Dictionary<string, IOpenApiSchema>
                    {
                        ["Empty"] = new OpenApiSchema { Type = JsonSchemaType.Object }
                    }
                }
            };

            return new("Empty", document);
        }
    }

    [Fact]
    public void unreferenced_schema_removal_keeps_schemas_referenced_by_reusable_components()
    {
        var document = new OpenApiDocument
        {
            Paths = new()
            {
                ["/ping"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Get] = new()
                        {
                            Responses = new()
                            {
                                ["204"] = new OpenApiResponse()
                            }
                        }
                    }
                }
            },
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["ComponentResponseModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["ComponentRequestModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["UnusedModel"] = new OpenApiSchema { Type = JsonSchemaType.Object }
                },
                Responses = new Dictionary<string, IOpenApiResponse>
                {
                    ["ReusableResponse"] = new OpenApiResponse
                    {
                        Content = new Dictionary<string, OpenApiMediaTypeValue>()
                        {
                            ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("ComponentResponseModel") }
                        }
                    }
                },
                RequestBodies = new Dictionary<string, IOpenApiRequestBody>
                {
                    ["ReusableRequest"] = new OpenApiRequestBody
                    {
                        Content = new Dictionary<string, OpenApiMediaTypeValue>()
                        {
                            ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("ComponentRequestModel") }
                        }
                    }
                }
            }
        };

        document.RemoveUnreferencedSchemas();

        document.Components.Schemas.ContainsKey("ComponentResponseModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("ComponentRequestModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("UnusedModel").ShouldBeFalse();
    }

    [Fact]
    public void unreferenced_schema_removal_resolves_operation_component_reference_wrappers()
    {
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["ResponseModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["RequestModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["UnusedModel"] = new OpenApiSchema { Type = JsonSchemaType.Object }
                }
            }
        };
        document.Components.Responses = new Dictionary<string, IOpenApiResponse>
        {
            ["ReusableResponse"] = new OpenApiResponse
            {
                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                {
                    ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("ResponseModel") }
                }
            }
        };
        document.Components.RequestBodies = new Dictionary<string, IOpenApiRequestBody>
        {
            ["ReusableRequest"] = new OpenApiRequestBody
            {
                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                {
                    ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("RequestModel") }
                }
            }
        };
        document.Paths = new()
        {
            ["/wrapped"] = new OpenApiPathItem
            {
                Operations = new()
                {
                    [HttpMethod.Post] = new()
                    {
                        RequestBody = new OpenApiRequestBodyReference("ReusableRequest", document),
                        Responses = new()
                        {
                            ["200"] = new OpenApiResponseReference("ReusableResponse", document)
                        }
                    }
                }
            }
        };

        document.RemoveUnreferencedSchemas();

        document.Components.Schemas.ContainsKey("ResponseModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("RequestModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("UnusedModel").ShouldBeFalse();
    }

    [Fact]
    public void unreferenced_schema_removal_keeps_schemas_referenced_by_extended_schema_members()
    {
        var document = new OpenApiDocument
        {
            Paths = new()
            {
                ["/extended"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Post] = new()
                        {
                            RequestBody = new OpenApiRequestBody
                            {
                                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                                {
                                    ["application/json"] = new OpenApiMediaType()
                                    {
                                        Schema = new OpenApiSchemaReference("Root")
                                    }
                                }
                            },
                            Responses = new()
                            {
                                ["200"] = new OpenApiResponse()
                            }
                        }
                    }
                }
            },
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Root"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        Not = new OpenApiSchemaReference("NotModel"),
                        PatternProperties = new Dictionary<string, IOpenApiSchema>
                        {
                            ["^item"] = new OpenApiSchemaReference("PatternModel")
                        },
                        Definitions = new Dictionary<string, IOpenApiSchema>
                        {
                            ["child"] = new OpenApiSchemaReference("DefinitionModel")
                        }
                    },
                    ["NotModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["PatternModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["DefinitionModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["UnusedModel"] = new OpenApiSchema { Type = JsonSchemaType.Object }
                }
            }
        };

        document.RemoveUnreferencedSchemas();

        document.Components.Schemas.ContainsKey("Root").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("NotModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("PatternModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("DefinitionModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("UnusedModel").ShouldBeFalse();
    }

    [Fact]
    public void unreferenced_schema_removal_runs_when_document_has_no_paths()
    {
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["KeptModel"] = new OpenApiSchema { Type = JsonSchemaType.Object },
                    ["UnusedModel"] = new OpenApiSchema { Type = JsonSchemaType.Object }
                },
                RequestBodies = new Dictionary<string, IOpenApiRequestBody>
                {
                    ["ReusableRequest"] = new OpenApiRequestBody
                    {
                        Content = new Dictionary<string, OpenApiMediaTypeValue>()
                        {
                            ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("KeptModel") }
                        }
                    }
                }
            },
            Paths = new()
        };

        document.RemoveUnreferencedSchemas();

        document.Components.Schemas.ContainsKey("KeptModel").ShouldBeTrue();
        document.Components.Schemas.ContainsKey("UnusedModel").ShouldBeFalse();
    }

    [Fact]
    public void request_body_property_removal_does_not_apply_naming_policy_when_disabled()
    {
        var operation = new OpenApiOperation
        {
            RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                {
                    ["application/json"] = new OpenApiMediaType()
                    {
                        Schema = new OpenApiSchema
                        {
                            Type = JsonSchemaType.Object,
                            Required = new HashSet<string> { "QueryValue", "queryValue" },
                            Properties = new Dictionary<string, IOpenApiSchema>
                            {
                                ["QueryValue"] = new OpenApiSchema { Type = JsonSchemaType.String },
                                ["queryValue"] = new OpenApiSchema { Type = JsonSchemaType.String }
                            }
                        }
                    }
                }
            }
        };
        var prop = typeof(NamingPolicyRequest).GetProperty(nameof(NamingPolicyRequest.QueryValue))!;
        var removedProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        operation.RemovePropFromRequestBody(
            prop,
            new(),
            new SharedContext().For(new OpenApiDocument()),
            "GET:/test",
            new() { UsePropertyNamingPolicy = false },
            JsonNamingPolicy.CamelCase,
            removedProps);
        var schema = operation.RequestBody!.Content!["application/json"].Schema.ShouldBeOfType<OpenApiSchema>();

        schema.Properties.ShouldNotBeNull();
        schema.Properties.ContainsKey("QueryValue").ShouldBeFalse();
        schema.Properties.ContainsKey("queryValue").ShouldBeTrue();
        schema.Required.ShouldNotBeNull();
        schema.Required.ShouldNotContain("QueryValue");
        schema.Required.ShouldContain("queryValue");
        removedProps.ShouldContain("QueryValue");
    }

    [Fact]
    public void promoted_request_body_schema_is_operation_localized_before_mutation()
    {
        var promotedComponent = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Required = new HashSet<string> { "name" },
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["name"] = new OpenApiSchema { Type = JsonSchemaType.String }
            }
        };
        var operation = new OpenApiOperation
        {
            RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                {
                    ["application/json"] = new OpenApiMediaType()
                    {
                        Schema = new OpenApiSchema
                        {
                            Type = JsonSchemaType.Object,
                            Properties = new Dictionary<string, IOpenApiSchema>
                            {
                                ["Body"] = promotedComponent
                            }
                        }
                    }
                }
            }
        };

        ApplyBodyOverrides(operation, typeof(PromotedBodyRequest));

        var promotedSchema = operation.RequestBody!.Content!["application/json"].Schema.ShouldBeOfType<OpenApiSchema>();

        promotedSchema.ShouldNotBeSameAs(promotedComponent);
        promotedSchema.Properties.ShouldNotBeSameAs(promotedComponent.Properties);
        promotedSchema.Required.ShouldNotBeSameAs(promotedComponent.Required);

        promotedSchema.Description = "endpoint-specific";
        promotedSchema.Properties!.Remove("name");
        promotedSchema.Required!.Remove("name");

        promotedComponent.Description.ShouldBeNull();
        promotedComponent.Properties!.Keys.ShouldBe(["name"]);
        promotedComponent.Required.ShouldBe(["name"]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void body_metadata_without_changes_keeps_shared_schema(bool includeProperty, bool includeDescription)
    {
        var propertySchema = new OpenApiSchema
        {
            Type = JsonSchemaType.String,
            Default = JsonValue.Create("existing"),
            Description = "existing description"
        };
        var componentSchema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>()
        };
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Request"] = componentSchema,
                    ["Property"] = propertySchema
                }
            }
        };

        if (includeProperty)
            componentSchema.Properties["name"] = new OpenApiSchemaReference("Property", document);

        var mediaType = new OpenApiMediaType { Schema = new OpenApiSchemaReference("Request", document) };
        var operation = new OpenApiOperation
        {
            RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, OpenApiMediaTypeValue>() { ["application/json"] = mediaType }
            }
        };
        var originalSchema = mediaType.Schema;
        var definition = new EndpointDefinition(typeof(object), typeof(BodyMetadataRequest), typeof(object));

        if (includeDescription || !includeProperty)
            definition.Summary(s => s.Params["name"] = "existing description");

        var generation = ApplyBodySchemaMetadata(operation, definition, document);

        mediaType.Schema.ShouldBeSameAs(originalSchema);
        generation.OperationSchemaVariants.ShouldBeEmpty();
        propertySchema.Default!.GetValue<string>().ShouldBe("existing");
    }

    [Fact]
    public void body_metadata_localizes_only_properties_that_change()
    {
        var nameSchema = new OpenApiSchema { Type = JsonSchemaType.String };
        var unchangedSchema = new OpenApiSchema { Type = JsonSchemaType.String, Default = JsonValue.Create("existing") };
        var componentSchema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>()
        };
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Request"] = componentSchema,
                    ["Name"] = nameSchema,
                    ["Unchanged"] = unchangedSchema
                }
            }
        };
        componentSchema.Properties["name"] = new OpenApiSchemaReference("Name", document);
        componentSchema.Properties["unchanged"] = new OpenApiSchemaReference("Unchanged", document);
        var mediaType = new OpenApiMediaType { Schema = new OpenApiSchemaReference("Request", document) };
        var operation = new OpenApiOperation
        {
            RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, OpenApiMediaTypeValue>() { ["application/json"] = mediaType }
            }
        };
        var definition = new EndpointDefinition(typeof(object), typeof(BodyMetadataRequest), typeof(object));
        definition.Summary(s => s.Params["name"] = "new description");

        var generation = ApplyBodySchemaMetadata(operation, definition, document);
        var localSchema = mediaType.Schema.ResolveSchema(generation)!;
        var localName = localSchema.Properties!["name"].ResolveSchema(generation)!;

        generation.OperationSchemaVariants.Count.ShouldBe(2);
        localName.Description.ShouldBe("new description");
        localName.Default!.GetValue<string>().ShouldBe("attribute default");
        localSchema.Properties["unchanged"].ShouldBeSameAs(componentSchema.Properties["unchanged"]);
        nameSchema.Description.ShouldBeNull();
        nameSchema.Default.ShouldBeNull();
    }

    static OpenApiGenerationState ApplyBodySchemaMetadata(OpenApiOperation operation, EndpointDefinition definition, OpenApiDocument document)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var sharedCtx = new SharedContext { NamingPolicy = JsonNamingPolicy.CamelCase };
        var generation = sharedCtx.For(document);
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), sharedCtx],
            culture: null)!;

        transformerType.GetMethod("ApplyBodySchemaMetadata")!
                       .Invoke(transformer, [operation, definition, null, "POST:/test", generation]);

        return generation;
    }

    sealed class BodyMetadataRequest
    {
        [System.ComponentModel.DefaultValue("attribute default")]
        public string Name { get; set; } = string.Empty;

        [System.ComponentModel.DefaultValue("attribute default")]
        public string Unchanged { get; set; } = string.Empty;
    }

    [Fact]
    public void response_param_descriptions_do_not_mutate_shared_component_schema()
    {
        var componentSchema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["name"] = new OpenApiSchema { Type = JsonSchemaType.String }
            }
        };
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["ResponseParamDescriptionResponse"] = componentSchema
                }
            }
        };
        var response = new OpenApiResponse
        {
            Content = new Dictionary<string, OpenApiMediaTypeValue>()
            {
                ["application/json"] = new OpenApiMediaType() { Schema = new OpenApiSchemaReference("ResponseParamDescriptionResponse", document) }
            }
        };

        var generation = ApplyResponseParamDescriptions(
            response,
            typeof(ResponseParamDescriptionResponse),
            new() { ["name"] = "operation-specific" });

        var operationSchemaRef = response.Content!["application/json"].Schema.ShouldBeOfType<OpenApiSchemaReference>();
        var operationSchema = generation.OperationSchemaVariants[operationSchemaRef.Reference.Id!];

        operationSchema.Properties!["name"].ShouldBeOfType<OpenApiSchema>().Description.ShouldBe("operation-specific");
        componentSchema.Properties!["name"].ShouldBeOfType<OpenApiSchema>().Description.ShouldBeNull();
    }

    [Fact]
    public void collection_response_param_descriptions_apply_to_local_item_schema()
    {
        var componentSchema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["displayName"] = new OpenApiSchema { Type = JsonSchemaType.String },
                ["sku_id"] = new OpenApiSchema { Type = JsonSchemaType.String }
            }
        };
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["ResponseParamDescriptionCollectionItem"] = componentSchema
                }
            }
        };
        var response = new OpenApiResponse
        {
            Content = new Dictionary<string, OpenApiMediaTypeValue>()
            {
                ["application/json"] = new OpenApiMediaType()
                {
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array,
                        Items = new OpenApiSchemaReference("ResponseParamDescriptionCollectionItem", document)
                    }
                }
            }
        };

        var generation = ApplyResponseParamDescriptions(
            response,
            typeof(List<ResponseParamDescriptionCollectionItem>),
            new()
            {
                [nameof(ResponseParamDescriptionCollectionItem.DisplayName)] = "item display name",
                [nameof(ResponseParamDescriptionCollectionItem.SkuCode)] = "item sku code"
            },
            JsonNamingPolicy.CamelCase);

        var arraySchema = response.Content!["application/json"].Schema.ShouldBeOfType<OpenApiSchema>();
        var itemSchemaRef = arraySchema.Items.ShouldBeOfType<OpenApiSchemaReference>();
        var itemSchema = generation.OperationSchemaVariants[itemSchemaRef.Reference.Id!];

        itemSchema.ShouldNotBeSameAs(componentSchema);
        itemSchema.Properties!["displayName"].ShouldBeOfType<OpenApiSchema>().Description.ShouldBe("item display name");
        itemSchema.Properties!["sku_id"].ShouldBeOfType<OpenApiSchema>().Description.ShouldBe("item sku code");
        componentSchema.Properties!["displayName"].ShouldBeOfType<OpenApiSchema>().Description.ShouldBeNull();
        componentSchema.Properties!["sku_id"].ShouldBeOfType<OpenApiSchema>().Description.ShouldBeNull();
    }

    [Fact]
    public void primitive_numeric_parameters_use_numeric_schemas()
    {
        var operation = new OpenApiOperation();
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), new SharedContext()],
            culture: null)!;
        var addParameter = transformerType.GetMethod("AddParameter", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var generation = new SharedContext().For(new OpenApiDocument());
        addParameter.Invoke(transformer, [operation, "routeValue", ParameterLocation.Path, null, generation, true, false, typeof(uint)]);
        addParameter.Invoke(transformer, [operation, "queryValue", ParameterLocation.Query, null, generation, null, false, typeof(ulong)]);
        addParameter.Invoke(transformer, [operation, "x-byte-value", ParameterLocation.Header, null, generation, null, false, typeof(byte)]);

        operation.Parameters.ShouldNotBeNull();
        var route = operation.Parameters.Single(p => p.Name == "routeValue");
        var query = operation.Parameters.Single(p => p.Name == "queryValue");
        var header = operation.Parameters.Single(p => p.Name == "x-byte-value");

        route.Schema.ShouldBeOfType<OpenApiSchema>().Type.ShouldBe(JsonSchemaType.Integer);
        ((OpenApiSchema)route.Schema!).Format.ShouldBe("int32");
        query.Schema.ShouldBeOfType<OpenApiSchema>().Type.ShouldBe(JsonSchemaType.Integer);
        ((OpenApiSchema)query.Schema!).Format.ShouldBe("int64");
        header.Schema.ShouldBeOfType<OpenApiSchema>().Type.ShouldBe(JsonSchemaType.Integer);
        ((OpenApiSchema)header.Schema!).Format.ShouldBe("int32");
    }

    [Theory]
    [InlineData(typeof(IFormFile), false)]
    [InlineData(typeof(IFormFileCollection), true)]
    [InlineData(typeof(IEnumerable<IFormFile>), true)]
    [InlineData(typeof(List<IFormFile>), true)]
    [InlineData(typeof(IFormFile[]), true)]
    public void form_file_schemas_use_binary_strings(Type type, bool isCollection)
    {
        var schema = type.GetSchemaForType().ShouldBeOfType<OpenApiSchema>();

        if (isCollection)
        {
            schema.Type.ShouldBe(JsonSchemaType.Array);
            schema = schema.Items.ShouldBeOfType<OpenApiSchema>();
        }

        schema.Type.ShouldBe(JsonSchemaType.String);
        schema.Format.ShouldBe("binary");
    }

    [Fact]
    public void form_file_schema_cleanup_rewrites_suffixed_refs_before_removing_components()
    {
        var requestSchema = new OpenApiSchema
        {
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["file"] = new OpenApiSchemaReference("IFormFile2"),
                ["metadata"] = new OpenApiSchemaReference("MyIFormFileMetadata")
            }
        };
        var document = new OpenApiDocument
        {
            Components = new()
            {
                Schemas = new Dictionary<string, IOpenApiSchema>
                {
                    ["Request"] = requestSchema,
                    ["IFormFile2"] = new OpenApiSchema(),
                    ["MyIFormFileMetadata"] = new OpenApiSchema()
                }
            }
        };

        document.RemoveFormFileSchemas();

        var fileSchema = requestSchema.Properties["file"].ShouldBeOfType<OpenApiSchema>();
        fileSchema.Type.ShouldBe(JsonSchemaType.String);
        fileSchema.Format.ShouldBe("binary");
        requestSchema.Properties["metadata"].ShouldBeOfType<OpenApiSchemaReference>();
        document.Components.Schemas.Keys.ShouldNotContain(static key => key.StartsWith("IFormFile", StringComparison.Ordinal));
        document.Components.Schemas.Keys.ShouldContain("MyIFormFileMetadata");
        document.GetReferencedSchemaRefs().ShouldNotContain(static refId => refId.StartsWith("IFormFile", StringComparison.Ordinal));
    }

    [Fact]
    public void byte_array_schema_uses_base64_string_instead_of_integer_array()
    {
        var schema = typeof(byte[]).GetSchemaForType().ShouldBeOfType<OpenApiSchema>();

        schema.Type.ShouldBe(JsonSchemaType.String);
        schema.Format.ShouldBe("byte");
        schema.Items.ShouldBeNull();
    }

    [Fact]
    public void non_json_byte_array_response_schema_is_normalized_to_binary()
    {
        var operation = new OpenApiOperation
        {
            Responses = new()
            {
                ["200"] = new OpenApiResponse
                {
                    Content = new Dictionary<string, OpenApiMediaTypeValue>()
                    {
                        ["application/octet-stream"] = new OpenApiMediaType() { Schema = typeof(byte[]).GetSchemaForType() },
                        ["application/json"] = new OpenApiMediaType() { Schema = typeof(byte[]).GetSchemaForType() }
                    }
                }
            }
        };

        FixBinaryFormats(operation);

        var binarySchema = operation.Responses["200"].Content!["application/octet-stream"].Schema.ShouldBeOfType<OpenApiSchema>();
        var jsonSchema = operation.Responses["200"].Content!["application/json"].Schema.ShouldBeOfType<OpenApiSchema>();

        binarySchema.Type.ShouldBe(JsonSchemaType.String);
        binarySchema.Format.ShouldBe("binary");
        jsonSchema.Type.ShouldBe(JsonSchemaType.String);
        jsonSchema.Format.ShouldBe("byte");
    }

    [Fact]
    public void type_sample_generation_uses_first_enum_value_and_dictionary_shape()
    {
        var sample = typeof(SampleGenerationRequest).GenerateSampleJsonNode(_jsonSerializerOptions).ShouldBeOfType<JsonObject>();

        sample["Status"]!.GetValue<int>().ShouldBe(5);
        var metadata = sample["Metadata"].ShouldBeOfType<JsonObject>();
        metadata["additionalProp1"]!.GetValue<string>().ShouldBe("additionalProp1");
    }

    [Fact]
    public void schema_sample_generation_prefers_enum_values_and_additional_properties()
    {
        var enumSample = CreateSchemaSample(
            new()
            {
                Type = JsonSchemaType.String,
                Enum = [JsonValue.Create("active")!]
            });
        var dictionarySample = CreateSchemaSample(
            new()
            {
                Type = JsonSchemaType.Object,
                AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.Integer }
            }).ShouldBeOfType<JsonObject>();

        enumSample!.GetValue<string>().ShouldBe("active");
        dictionarySample["additionalProp1"]!.GetValue<int>().ShouldBe(0);
    }

    [Fact]
    public void schema_example_normalization_replaces_invalid_enum_values()
    {
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.String,
            Enum = [JsonValue.Create("active")!]
        };
        var normalized = NormalizeSchemaExample(JsonValue.Create("invalid")!, schema);

        normalized!.GetValue<string>().ShouldBe("active");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void enum_examples_skip_leading_null_values(int leadingNulls)
    {
        var value = JsonValue.Create("active")!;
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.String | JsonSchemaType.Null,
            Enum = Enumerable.Repeat<JsonNode>(null!, leadingNulls).ToList()
        };
        schema.Enum.Add(value);
        schema.Enum.Add(JsonValue.Create("inactive")!);
        schema.Enum.Add(null!);

        var normalized = NormalizeSchemaExample(JsonValue.Create("invalid")!, schema);
        var sample = CreateSchemaSample(schema);

        normalized!.GetValue<string>().ShouldBe("active");
        sample!.GetValue<string>().ShouldBe("active");
        normalized.ShouldNotBeSameAs(value);
        sample.ShouldNotBeSameAs(value);
        schema.Enum.Count.ShouldBe(leadingNulls + 3);
        schema.Enum[leadingNulls].ShouldBeSameAs(value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void enum_examples_without_defined_values_keep_the_existing_example(int nullCount)
    {
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.String | JsonSchemaType.Null,
            Enum = Enumerable.Repeat<JsonNode>(null!, nullCount).ToList()
        };
        var example = JsonValue.Create("existing")!;

        NormalizeSchemaExample(example, schema).ShouldBeSameAs(example);
    }

    [Fact]
    public void schema_example_normalization_handles_nested_arrays_without_reparenting()
    {
        var schema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["items"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Array,
                    Items = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Object,
                        Properties = new Dictionary<string, IOpenApiSchema>
                        {
                            ["id"] = new OpenApiSchema { Type = JsonSchemaType.String },
                            ["value"] = new OpenApiSchema { Type = JsonSchemaType.Integer }
                        }
                    }
                }
            }
        };
        var example = JsonNode.Parse("""
                                     {
                                       "items": [
                                         {
                                           "id": "a",
                                           "value": 1
                                         }
                                       ]
                                     }
                                     """)!;

        var normalized = NormalizeSchemaExample(example, schema)!;

        normalized["items"]![0]!["id"]!.GetValue<string>().ShouldBe("a");
        normalized["items"]![0]!["value"]!.GetValue<int>().ShouldBe(1);
    }

    [Fact]
    public void empty_request_dto_validation_rejects_dtos_without_bindable_properties()
    {
        var ex = Should.Throw<NotSupportedException>(() => ValidateRequestDto(typeof(EmptyOpenApiRequest), false));

        ex.Message.ShouldContain(typeof(EmptyOpenApiRequest).FullName!);
        ex.Message.ShouldContain(typeof(object).FullName!);
    }

    [Fact]
    public void empty_request_dto_validation_allows_collections_empty_request_and_hidden_doc_properties()
    {
        Should.NotThrow(() => ValidateRequestDto(typeof(List<EmptyOpenApiRequest>), true));
        Should.NotThrow(() => ValidateRequestDto(Types.EmptyRequest, false));
        Should.NotThrow(() => ValidateRequestDto(typeof(HiddenDocsBindableRequest), false));
    }

    [Fact]
    public void query_parameter_discovery_respects_dont_bind_query_source()
    {
        ShouldAddQueryParam(nameof(QueryBindingSourcesRequest.DisabledQuery), true).ShouldBeFalse();
        ShouldAddQueryParam(nameof(QueryBindingSourcesRequest.FormOnly), true).ShouldBeFalse();
        ShouldAddQueryParam(nameof(QueryBindingSourcesRequest.RouteOnly), true).ShouldBeFalse();
        ShouldAddQueryParam(nameof(QueryBindingSourcesRequest.ExplicitQuery), false).ShouldBeTrue();
    }

    [Fact]
    public void constructor_defaulted_query_parameter_is_not_required_by_default()
    {
        var operation = new OpenApiOperation();
        var prop = typeof(ConstructorDefaultQueryRequest).GetProperty(nameof(ConstructorDefaultQueryRequest.Page))!;

        AddParameter(operation, "page", ParameterLocation.Query, prop);

        operation.Parameters!.Single().Required.ShouldBeFalse();
    }

    [Fact]
    public void explicit_requiredness_overrides_constructor_defaulted_query_parameter()
    {
        var operation = new OpenApiOperation();
        var prop = typeof(ConstructorDefaultQueryRequest).GetProperty(nameof(ConstructorDefaultQueryRequest.Page))!;

        AddParameter(operation, "page", ParameterLocation.Query, prop, true);

        operation.Parameters!.Single().Required.ShouldBeTrue();
    }

    [Fact]
    public void inherited_nullable_query_parameter_is_not_required()
    {
        var operation = new OpenApiOperation();
        var prop = typeof(InheritedNullableQueryRequest).GetProperty(nameof(InheritedNullableQueryRequest.Optional))!;

        AddParameter(operation, "optional", ParameterLocation.Query, prop);

        operation.Parameters!.Single().Required.ShouldBeFalse();
    }

    [Fact]
    public void from_form_promotion_keeps_only_actual_form_content_type()
    {
        var operation = CreateFormPromotionOperation();
        var epDef = new EndpointDefinition(typeof(object), typeof(FromFormPromotionRequest), typeof(object));
        epDef.AllowFormData(urlEncoded: true);

        ApplyBodyOverrides(operation, epDef);

        var content = operation.RequestBody!.Content!;

        content.Keys.ShouldBe(["application/x-www-form-urlencoded"]);
        content["application/x-www-form-urlencoded"].Schema.ShouldBeOfType<OpenApiSchema>()
                                                    .Properties!.Keys.ShouldBe(["name"]);
    }

    [Fact]
    public void from_body_promotion_does_not_prune_json_content_types()
    {
        var operation = CreateBodyPromotionOperation();
        var epDef = new EndpointDefinition(typeof(object), typeof(FromBodyPromotionRequest), typeof(object));

        ApplyBodyOverrides(operation, epDef);

        operation.RequestBody!.Content!.Keys.ShouldBe(["application/json", "*/*"]);
    }

    [Fact]
    public void complex_from_query_property_is_documented_as_flattened_query_parameters()
    {
        var operation = new OpenApiOperation();
        var prop = typeof(ComplexFromQueryRequest).GetProperty(nameof(ComplexFromQueryRequest.Filter))!;

        AddComplexFromQueryParameters(operation, prop).ShouldBeTrue();

        var parameters = operation.Parameters!.Cast<OpenApiParameter>().ToArray();

        parameters.Select(p => p.Name).ShouldBe(["City", "zip", "Tags", "Metadata", "Addresses[0].Street"]);
        parameters.Any(p => p.Name == "Filter").ShouldBeFalse();
        parameters.Single(p => p.Name == "Metadata").Content.ShouldNotBeNull();
        parameters.Single(p => p.Name == "City").Content.ShouldBeNull();
    }

    [Fact]
    public void missing_response_content_for_collection_uses_array_schema()
    {
        var response = new OpenApiResponse();
        var sharedCtx = new SharedContext();
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.ResponseOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), sharedCtx],
            culture: null)!;
        var addMissingResponseContent = transformerType.GetMethod("AddMissingResponseContent", BindingFlags.Instance | BindingFlags.NonPublic)!;

        var generation = sharedCtx.For(new OpenApiDocument());
        addMissingResponseContent.Invoke(transformer, [response, new ProducesMetadata(typeof(List<MissingSchemaCollectionItem>)), generation]);

        var schema = response.Content!["application/json"].Schema.ShouldBeOfType<OpenApiSchema>();

        schema.Type.ShouldBe(JsonSchemaType.Array);
        schema.Items.ShouldBeOfType<OpenApiSchemaReference>();
        generation.MissingSchemaTypes.ContainsKey(SchemaNameGenerator.GetReferenceId(typeof(MissingSchemaCollectionItem), false)!).ShouldBeTrue();
        generation.MissingSchemaTypes.Keys.ShouldNotContain(SchemaNameGenerator.GetReferenceId(typeof(List<MissingSchemaCollectionItem>), false)!);
    }

    [Fact]
    public void updated_parameter_schema_registers_missing_schema_references()
    {
        var operation = new OpenApiOperation
        {
            Parameters =
            [
                new OpenApiParameter
                {
                    Name = "status",
                    In = ParameterLocation.Path,
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                }
            ]
        };
        var sharedCtx = new SharedContext();

        var generation = UpdateParameterSchema(operation, "status", typeof(RouteStatus), sharedCtx);

        operation.Parameters.Single().Schema.ShouldBeOfType<OpenApiSchemaReference>();
        generation.MissingSchemaTypes.ContainsKey(SchemaNameGenerator.GetReferenceId(typeof(RouteStatus), false)!).ShouldBeTrue();
    }

    sealed class ThrowingSerializableObject
    {
        public string Value => throw new InvalidOperationException("serialization failed");
    }

    sealed class MissingSchemaCollectionItem
    {
        public string Name { get; set; } = string.Empty;
    }

    sealed class ResponseParamDescriptionResponse
    {
        public string Name { get; set; } = string.Empty;
    }

    sealed class ResponseParamDescriptionCollectionItem
    {
        public string DisplayName { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("sku_id")]
        public string SkuCode { get; set; } = string.Empty;
    }

    enum RouteStatus
    {
        Pending,
        Complete
    }

    sealed class NamingPolicyRequest
    {
        public string QueryValue { get; set; } = string.Empty;
    }

    sealed class SampleGenerationRequest
    {
        public SampleGenerationStatus Status { get; set; }

        public Dictionary<string, string> Metadata { get; set; } = [];
    }

    sealed class EmptyOpenApiRequest;

    sealed class HiddenDocsBindableRequest
    {
        [HideFromDocs]
        public string Name { get; set; } = string.Empty;
    }

    sealed class QueryBindingSourcesRequest
    {
        [DontBind(Source.QueryParam)]
        public string DisabledQuery { get; set; } = string.Empty;

        [FormField]
        public string FormOnly { get; set; } = string.Empty;

        [RouteParam]
        public string RouteOnly { get; set; } = string.Empty;

        [QueryParam]
        public string ExplicitQuery { get; set; } = string.Empty;
    }

    sealed class FromFormPromotionRequest
    {
        [FromForm]
        public FormPromotionPayload Payload { get; set; } = new();
    }

    sealed class FromBodyPromotionRequest
    {
        [FromBody]
        public FormPromotionPayload Payload { get; set; } = new();
    }

    sealed class ComplexFromQueryRequest
    {
        [FromQuery]
        public ComplexQueryFilter Filter { get; set; } = new();
    }

    sealed class ComplexQueryFilter
    {
        public string City { get; set; } = string.Empty;

        [BindFrom("zip")]
        public int ZipCode { get; set; }

        public string[] Tags { get; set; } = [];

        public Dictionary<string, string> Metadata { get; set; } = [];

        public List<ComplexQueryAddress> Addresses { get; set; } = [];
    }

    sealed class ComplexQueryAddress
    {
        public string Street { get; set; } = string.Empty;
    }

    sealed class FormPromotionPayload
    {
        public string Name { get; set; } = string.Empty;
    }

    enum SampleGenerationStatus
    {
        Active = 5
    }

    sealed class PromotedBodyRequest
    {
        [FromBody]
        public PromotedBody Body { get; set; } = new();
    }

    sealed class PromotedBody
    {
        public string Name { get; set; } = string.Empty;
    }

    static void ApplyBodyOverrides(OpenApiOperation operation, Type requestType)
        => ApplyBodyOverrides(operation, new EndpointDefinition(typeof(object), requestType, typeof(object)));

    static void ApplyBodyOverrides(OpenApiOperation operation, EndpointDefinition epDef)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), new SharedContext()],
            culture: null)!;

        transformerType.GetMethod("ApplyBodyOverrides", BindingFlags.Instance | BindingFlags.Public)!
                       .Invoke(transformer, [operation, epDef, "GET:/test", new SharedContext().For(new OpenApiDocument())]);
    }

    static OpenApiOperation CreateFormPromotionOperation()
    {
        var operation = CreatePromotionOperation();
        operation.RequestBody!.Content!["application/x-www-form-urlencoded"] = new OpenApiMediaType()
        {
            Schema = ClonePromotionWrapperSchema()
        };

        return operation;
    }

    static OpenApiOperation CreateBodyPromotionOperation()
        => CreatePromotionOperation();

    static OpenApiOperation CreatePromotionOperation()
        => new()
        {
            RequestBody = new OpenApiRequestBody
            {
                Content = new Dictionary<string, OpenApiMediaTypeValue>()
                {
                    ["application/json"] = new OpenApiMediaType() { Schema = ClonePromotionWrapperSchema() },
                    ["*/*"] = new OpenApiMediaType() { Schema = ClonePromotionWrapperSchema() }
                }
            }
        };

    static OpenApiSchema ClonePromotionWrapperSchema()
        => new()
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["Payload"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object,
                    Properties = new Dictionary<string, IOpenApiSchema>
                    {
                        ["name"] = new OpenApiSchema { Type = JsonSchemaType.String }
                    }
                }
            }
        };

    static JsonNode? CreateSchemaSample(OpenApiSchema schema)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), new SharedContext()],
            culture: null)!;

        return (JsonNode?)transformerType.GetMethod("CreateSampleFromSchema", BindingFlags.Instance | BindingFlags.NonPublic)!
                                         .Invoke(transformer, [schema, new SharedContext().For(new OpenApiDocument()), null]);
    }

    static JsonNode? NormalizeSchemaExample(JsonNode example, OpenApiSchema schema)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), new SharedContext()],
            culture: null)!;

        return (JsonNode?)transformerType.GetMethod("NormalizeExampleNode", BindingFlags.Instance | BindingFlags.NonPublic)!
                                         .Invoke(transformer, [example, schema, null, new SharedContext().For(new OpenApiDocument())]);
    }

    static void ValidateRequestDto(Type requestType, bool isCollection)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var epDef = new EndpointDefinition(typeof(object), requestType, typeof(object));

        try
        {
            transformerType.GetMethod("ValidateRequestDto", BindingFlags.Static | BindingFlags.NonPublic)!
                           .Invoke(null, [epDef, requestType, isCollection]);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }

    static bool ShouldAddQueryParam(string propertyName, bool isGetRequest)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var prop = typeof(QueryBindingSourcesRequest).GetProperty(propertyName)!;
        var metadata = OperationReflectionCache.GetPropertyMetadata(prop);

        return (bool)transformerType.GetMethod("ShouldAddQueryParam", BindingFlags.Static | BindingFlags.NonPublic)!
                                    .Invoke(null, [prop, metadata, new OpenApiOperation(), propertyName, isGetRequest])!;
    }

    static bool AddComplexFromQueryParameters(OpenApiOperation operation, PropertyInfo prop)
    {
        var assembly = typeof(FastEndpoints.OpenApi.Extensions).Assembly;
        var docOpts = new DocumentOptions();
        var sharedCtx = new SharedContext();
        var parameterFactoryType = assembly.GetType("FastEndpoints.OpenApi.OperationParameterFactory", throwOnError: true)!;
        var parameterNameResolverType = assembly.GetType("FastEndpoints.OpenApi.OperationParameterNameResolver", throwOnError: true)!;
        var expanderType = assembly.GetType("FastEndpoints.OpenApi.ComplexQueryParameterExpander", throwOnError: true)!;
        var parameterFactory = Activator.CreateInstance(
            parameterFactoryType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [docOpts, sharedCtx],
            culture: null)!;
        var parameterNameResolver = Activator.CreateInstance(
            parameterNameResolverType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [docOpts, sharedCtx],
            culture: null)!;
        var expander = Activator.CreateInstance(
            expanderType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [parameterFactory, parameterNameResolver],
            culture: null)!;

        return (bool)expanderType.GetMethod("TryAdd", BindingFlags.Instance | BindingFlags.NonPublic)!
                                  .Invoke(expander, [operation, prop, false, sharedCtx.For(new OpenApiDocument())])!;
    }

    static void FixBinaryFormats(OpenApiOperation operation)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.ResponseOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), new SharedContext()],
            culture: null)!;

        transformerType.GetMethod("FixBinaryFormats", BindingFlags.Instance | BindingFlags.Public)!
                       .Invoke(transformer, [operation, "GET:/test", new SharedContext().For(new OpenApiDocument())]);
    }

    static OpenApiGenerationState UpdateParameterSchema(OpenApiOperation operation, string name, Type type, SharedContext sharedCtx)
    {
        var generation = sharedCtx.For(new OpenApiDocument());
        var parameterCollectionType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                            .GetType("FastEndpoints.OpenApi.OperationParameterCollection", throwOnError: true)!;

        parameterCollectionType.GetMethod("UpdateSchema", BindingFlags.Static | BindingFlags.NonPublic)!
                               .Invoke(null, [operation, ParameterLocation.Path, name, type, sharedCtx, generation, false]);

        return generation;
    }

    static OpenApiGenerationState ApplyResponseParamDescriptions(OpenApiResponse response,
                                                        Type responseType,
                                                        Dictionary<string, string> descriptions,
                                                        JsonNamingPolicy? namingPolicy = null)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.ResponseOperationTransformer", throwOnError: true)!;
        var sharedCtx = new SharedContext { NamingPolicy = namingPolicy };
        var generation = sharedCtx.For(new OpenApiDocument());
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), sharedCtx],
            culture: null)!;

        transformerType.GetMethod("ApplyParamDescriptions", BindingFlags.Instance | BindingFlags.NonPublic)!
                       .Invoke(transformer, [response, descriptions, responseType, "GET:/test", "response.200", generation]);

        return generation;
    }

    sealed class EmptyServiceProvider : IServiceProvider
    {
        public static EmptyServiceProvider Instance { get; } = new();

        public object? GetService(Type serviceType)
            => null;
    }

    static void AddParameter(OpenApiOperation operation, string name, ParameterLocation location, PropertyInfo prop, bool? isRequired = null)
    {
        var transformerType = typeof(FastEndpoints.OpenApi.Extensions).Assembly
                                                                      .GetType("FastEndpoints.OpenApi.RequestOperationTransformer", throwOnError: true)!;
        var transformer = Activator.CreateInstance(
            transformerType,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [new DocumentOptions(), new SharedContext()],
            culture: null)!;

        transformerType.GetMethod("AddParameter", BindingFlags.Instance | BindingFlags.NonPublic)!
                       .Invoke(transformer, [operation, name, location, prop, new SharedContext().For(new OpenApiDocument()), isRequired, false, null]);
    }

    static string? GetReferenceId(OpenApiSchemaReference schemaRef)
        => schemaRef.Reference.Id ?? schemaRef.Id;

    sealed class ConstructorDefaultQueryRequest
    {
        public ConstructorDefaultQueryRequest(int page = 1)
        {
            Page = page;
        }

        public int Page { get; }
    }

    sealed class InheritedNullableQueryRequest : InheritedNullableQueryBase;

    class InheritedNullableQueryBase
    {
        public string? Optional { get; init; }
    }

    sealed class ProducesMetadata(Type type) : IProducesResponseTypeMetadata
    {
        public Type? Type { get; } = type;
        public int StatusCode => 200;
        public IEnumerable<string> ContentTypes { get; } = ["application/json"];
    }

    sealed class PrefixNamingPolicy : JsonNamingPolicy
    {
        public override string ConvertName(string name)
            => "x_" + name;
    }
}
