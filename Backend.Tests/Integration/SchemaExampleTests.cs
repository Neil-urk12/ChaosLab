using System.Text.Json;
using Backend.Features.ApiSpecs;

namespace Backend.Tests.Integration;

// What the runner sends when the spec has the values. Specs are read as an import reads them, so no database is needed.
public sealed class SchemaExampleTests
{
    private const string Components = """
            City: {type: string, examples: [Cebu]}
            Status: {type: string, enum: [open, closed]}
            Address: {type: object, required: [city], properties: {city: {$ref: "#/components/schemas/City"}, zip: {type: string, examples: ["6000"]}}}
            Named: {type: object, required: [name], properties: {name: {type: string}}, examples: [{name: first}, {name: second}]}
            Bare: {type: object, required: [name], properties: {name: {type: string}}}
            Alias: {$ref: "#/components/schemas/Address"}
            Payment: {type: object, required: [method, amount], properties: {method: {type: string}, amount: {type: number}}, example: {method: cash, amount: 1}}
            CardPayment: {allOf: [{$ref: "#/components/schemas/Payment"}, {type: object, required: [last4], properties: {last4: {type: string}}}], example: {method: card, amount: 50, last4: "4242"}}
            Animal: {type: object, required: [kind], properties: {kind: {type: string, enum: [cat, dog]}}}
            Dog: {allOf: [{$ref: "#/components/schemas/Animal"}, {type: object, required: [name], properties: {kind: {type: string, enum: [dog]}, name: {type: string, examples: [Rex]}}}]}
            Vehicle: {type: object, required: [type], properties: {type: {type: string, enum: [car, van]}}, discriminator: {propertyName: type, mapping: {car: "#/components/schemas/Car", van: "#/components/schemas/Van"}}}
            Van: {allOf: [{$ref: "#/components/schemas/Vehicle"}, {type: object, required: [seats], properties: {seats: {type: integer, examples: [12]}}}]}
            Truck: {allOf: [{$ref: "#/components/schemas/Vehicle"}, {type: object}]}
            VanAlias: {$ref: "#/components/schemas/Van"}
            Event: {allOf: [{$ref: "#/components/schemas/Address"}, {type: object, required: [kind], properties: {kind: {type: string}}, discriminator: {propertyName: kind}}]}
            Party: {allOf: [{$ref: "#/components/schemas/Event"}]}
            BareAlias: {$ref: "#/components/schemas/Bare"}
            Node: {type: object, required: [child], properties: {child: {$ref: "#/components/schemas/Node"}}}
        """;

    private static async Task<TestValues.Filled> FillAsync(string schema, string components = Components, string version = "3.1.0",
        string parameters = "[]")
    {
        var (spec, issues) = await SpecDocument.ReadAsync($"""
            openapi: {version}
            info:
              title: Examples
              version: "1.0"
            components:
              schemas:
            {components}
            paths:
              /things:
                post:
                  parameters: {parameters}
                  requestBody:
                    required: true
                    content:
                      application/json:
                        schema: {schema}
                  responses:
                    "200":
                      description: ok
            """, CancellationToken.None);
        Assert.NotNull(spec);
        Assert.DoesNotContain(issues, issue => issue.Severity == IssueSeverity.Error);
        var endpoint = Assert.Single(spec.Endpoints);
        return TestValues.Fill(spec.Document.RootElement, endpoint.Parameters.RootElement, endpoint.RequestBodySchema!.RootElement, null);
    }

    [Theory]
    // The first of the list, on the schema, behind its $ref, or beside the $ref, which wins.
    [InlineData("""{type: object, examples: [{a: 1}, {a: 2}]}""", """{"a":1}""")]
    [InlineData("""{$ref: "#/components/schemas/Named"}""", """{"name":"first"}""")]
    [InlineData("""{$ref: "#/components/schemas/Named", examples: [{name: here}]}""", """{"name":"here"}""")]
    [InlineData("""{$ref: "#/components/schemas/Bare", examples: [{name: here}]}""", """{"name":"here"}""")]
    // example and default come before examples, and examples before enum.
    [InlineData("""{type: object, default: {a: 0}, examples: [{a: 1}]}""", """{"a":0}""")]
    [InlineData("""{type: object, enum: [{a: 2}], examples: [{a: 1}]}""", """{"a":1}""")]
    // Built from the required properties, at any depth.
    [InlineData("""{$ref: "#/components/schemas/Address"}""", """{"city":"Cebu"}""")]
    [InlineData("""{$ref: "#/components/schemas/Alias"}""", """{"city":"Cebu"}""")]
    [InlineData("""{type: object, required: [to, status], properties: {to: {$ref: "#/components/schemas/Address"}, status: {$ref: "#/components/schemas/Status"}}}""",
        """{"to":{"city":"Cebu"},"status":"open"}""")]
    [InlineData("""{type: array, items: {$ref: "#/components/schemas/Address"}}""", """[{"city":"Cebu"}]""")]
    [InlineData("""{type: object, required: [to], properties: {to: {anyOf: [{$ref: "#/components/schemas/Address"}, {type: "null"}]}}}""", """{"to":{"city":"Cebu"}}""")]
    [InlineData("""{allOf: [{$ref: "#/components/schemas/Named"}, {type: object, required: [size], properties: {size: {type: integer, examples: [3]}}}]}""",
        """{"name":"first","size":3}""")]
    [InlineData("""{type: object, required: [status], properties: {status: {allOf: [{$ref: "#/components/schemas/Status"}]}}}""", """{"status":"open"}""")]
    // The server sets a read-only property.
    [InlineData("""{type: object, required: [id, a], properties: {id: {type: integer, readOnly: true}, a: {type: integer, examples: [1]}}}""", """{"a":1}""")]
    // A subtype's own example or value comes before its base's, and a value must suit both.
    [InlineData("""{description: By card, allOf: [{$ref: "#/components/schemas/CardPayment"}]}""", """{"method":"card","amount":50,"last4":"4242"}""")]
    [InlineData("""{allOf: [{$ref: "#/components/schemas/CardPayment"}, {type: object, required: [size], properties: {size: {type: integer, examples: [3]}}}]}""",
        """{"method":"card","amount":50,"last4":"4242","size":3}""")]
    [InlineData("""{$ref: "#/components/schemas/Dog"}""", """{"kind":"dog","name":"Rex"}""")]
    [InlineData("""{allOf: [{$ref: "#/components/schemas/Animal"}, {properties: {kind: {const: dog}}}]}""", """{"kind":"dog"}""")]
    [InlineData("""{allOf: [{$ref: "#/components/schemas/Payment"}, {properties: {method: {type: string, examples: [card]}}}]}""", """{"method":"card","amount":1}""")]
    // The discriminator says which value a subtype takes: its name in the mapping, or else the schema's.
    [InlineData("""{$ref: "#/components/schemas/Van"}""", """{"type":"van","seats":12}""")]
    [InlineData("""{$ref: "#/components/schemas/VanAlias"}""", """{"type":"van","seats":12}""")]
    [InlineData("""{$ref: "#/components/schemas/Party"}""", """{"city":"Cebu","kind":"Party"}""")]
    // Behind a $ref to a $ref.
    [InlineData("""{allOf: [{$ref: "#/components/schemas/Alias"}, {type: object, required: [size], properties: {size: {type: integer, examples: [3]}}}]}""",
        """{"city":"Cebu","size":3}""")]
    // What stands beside a $ref counts, but a null there doesn't hide the schema's own example.
    [InlineData("""{$ref: "#/components/schemas/Address", required: [zip]}""", """{"city":"Cebu","zip":"6000"}""")]
    [InlineData("""{allOf: [{$ref: "#/components/schemas/Named", examples: [{name: here}]}]}""", """{"name":"here"}""")]
    [InlineData("""{$ref: "#/components/schemas/Named", default: null}""", """{"name":"first"}""")]
    public async Task Fills_a_body_from_the_values_in_its_schema(string schema, string expected)
    {
        var filled = await FillAsync(schema);
        Assert.Empty(filled.Missing);
        Assert.True(filled.BodyInput!.HasExample);
        Assert.Equal(expected, JsonSerializer.Serialize(filled.Body));
    }

    [Theory]
    // One required property without a value, wherever it is, leaves the body to the user.
    [InlineData("""{$ref: "#/components/schemas/Bare"}""")]
    [InlineData("""{type: object, required: [a, b], properties: {a: {type: string, examples: [x]}, b: {type: string}}}""")]
    [InlineData("""{type: object, required: [a, b], properties: {a: {type: string, examples: [x]}}}""")]
    [InlineData("""{type: array, items: {$ref: "#/components/schemas/Bare"}}""")]
    [InlineData("""{type: array, minItems: 2, items: {$ref: "#/components/schemas/Address"}}""")]
    [InlineData("""{$ref: "#/components/schemas/Node"}""")]
    [InlineData("""{allOf: [{$ref: "#/components/schemas/BareAlias"}, {type: object, required: [size], properties: {size: {type: integer, examples: [3]}}}]}""")]
    [InlineData("""{$ref: "#/components/schemas/Address", required: [street], properties: {street: {type: string}}}""")]
    [InlineData("""{$ref: "#/components/schemas/Bare", default: null}""")]
    // Part of the schema is in another file.
    [InlineData("""{allOf: [{$ref: "shared.yaml#/components/schemas/Base"}, {type: object, required: [size], properties: {size: {type: integer, examples: [3]}}}]}""")]
    // No value suits both the base and the subtype, or the subtype has no value of its own.
    [InlineData("""{allOf: [{$ref: "#/components/schemas/Animal"}, {properties: {kind: {const: bird}}}]}""")]
    [InlineData("""{$ref: "#/components/schemas/Truck"}""")]
    [InlineData("""{$ref: "#/components/schemas/Event"}""")]
    // Nothing is required, and nothing says which option to send.
    [InlineData("""{type: object, properties: {a: {type: string, examples: [x]}}}""")]
    [InlineData("""{type: object, examples: []}""")]
    [InlineData("""{oneOf: [{$ref: "#/components/schemas/Address"}, {$ref: "#/components/schemas/Named"}]}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, examples: [x]}}, oneOf: [{required: [b]}, {required: [c]}]}""")]
    public async Task Makes_nothing_up_when_the_schema_lacks_a_value(string schema)
    {
        var filled = await FillAsync(schema);
        Assert.Null(filled.Body);
        Assert.Equal([TestValues.BodyLabel], filled.Missing);
    }

    [Theory]
    // YAML reads an unquoted 6004 as a number. A field that only takes text gets it as text, wherever its type is declared.
    [InlineData("""{type: object, required: [zip], properties: {zip: {type: string, example: 6004}}}""", """{"zip":"6004"}""")]
    [InlineData("""{type: object, required: [a, b], properties: {a: {type: string, enum: [1, 2]}, b: {type: ["string", "null"], default: true}}}""",
        """{"a":"1","b":"true"}""")]
    [InlineData("""{type: object, required: [name], properties: {name: {$ref: "#/components/schemas/City", example: 1.50}}}""", """{"name":"1.50"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {anyOf: [{type: string}, {type: "null"}], examples: [5]}}}""", """{"a":"5"}""")]
    [InlineData("""{type: array, items: {type: string, example: 5}}""", """["5"]""")]
    // Also inside an example for the whole body.
    [InlineData("""{allOf: [{$ref: "#/components/schemas/Address"}], example: {city: 1, zip: 6004, other: 3}}""", """{"city":"1","zip":"6004","other":3}""")]
    [InlineData("""{type: array, items: {$ref: "#/components/schemas/Address"}, example: [{city: Cebu, zip: 6004}]}""", """[{"city":"Cebu","zip":"6004"}]""")]
    // A number stays one where the schema takes numbers, or doesn't say.
    [InlineData("""{type: object, example: {a: 1}, properties: {a: {type: [string, integer]}}}""", """{"a":1}""")]
    [InlineData("""{type: object, example: {a: 1}, properties: {a: {oneOf: [{type: string}, {type: integer}]}}}""", """{"a":1}""")]
    [InlineData("""{type: object, example: {a: 1, b: null}, properties: {a: {type: integer}, b: {type: [string, "null"]}}}""", """{"a":1,"b":null}""")]
    public async Task Sends_an_unquoted_number_as_text_where_the_schema_takes_only_text(string schema, string expected) =>
        Assert.Equal(expected, JsonSerializer.Serialize((await FillAsync(schema)).Body));

    [Theory]
    [InlineData("""{type: object, required: [type, a], properties: {type: {type: string, const: card}, a: {type: string, examples: [x]}}}""",
        """{"type":"card","a":"x"}""")]
    // The spec is stored with every const as text, so the type says what it was.
    [InlineData("""{type: object, required: [a, b, c, d], properties: {a: {type: integer, const: 1}, b: {type: number, const: 1.5}, c: {type: boolean, const: true}, d: {type: string, const: "1"}}}""",
        """{"a":1,"b":1.5,"c":true,"d":"1"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {const: card}}}""", """{"a":"card"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, const: card, example: cash}}}""", """{"a":"card"}""")]
    [InlineData("""{allOf: [{type: object, required: [n], properties: {n: {type: integer, enum: [1, 2]}}}, {properties: {n: {const: 2}}}]}""", """{"n":2}""")]
    // Written without quotes, 0917 is stored as "917" and true as "True". The field's own values may show what was meant.
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, const: 0917, example: "0917"}}}""", """{"a":"0917"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, const: true, default: "true"}}}""", """{"a":"true"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, const: false, enum: ["false"]}}}""", """{"a":"false"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, const: true, example: true}}}""", """{"a":"true"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, const: "true"}}}""", """{"a":"true"}""")]
    [InlineData("""{type: object, required: [a], properties: {a: {type: string, const: "1", enum: ["01", "1"]}}}""", """{"a":"1"}""")]
    public async Task Uses_a_const(string schema, string expected) =>
        Assert.Equal(expected, JsonSerializer.Serialize((await FillAsync(schema)).Body));

    [Theory]
    [InlineData("{const: 5}")]
    // Stored as "True", which is most likely not what the spec has.
    [InlineData("{type: string, const: true}")]
    public async Task A_const_without_a_certain_value_is_left_to_the_user(string schema) =>
        Assert.Equal([TestValues.BodyLabel], (await FillAsync($"{{type: object, required: [a], properties: {{a: {schema}}}}}")).Missing);

    [Fact]
    public async Task Reports_a_text_const_that_may_have_lost_characters() =>
        Assert.Equal(["917"], (await FillAsync("""{type: object, required: [a, b], properties: {a: {type: string, const: 0917}, b: {type: string, const: 0918, example: "0918"}}}""")).AsText);

    [Fact]
    public async Task Reports_the_numbers_it_sends_as_text_unless_a_saved_value_replaces_them()
    {
        var (spec, _) = await SpecDocument.ReadAsync("""
            openapi: 3.0.3
            info: {title: Phones, version: "1"}
            paths:
              /phones:
                post:
                  parameters:
                    - {name: area, in: query, required: true, example: 032, schema: {type: string}}
                    - {name: page, in: query, required: true, example: 01, schema: {type: integer}}
                  requestBody:
                    required: true
                    content:
                      application/json:
                        schema: {type: object, properties: {phone: {type: string}, alt: {type: string}}}
                        example: {phone: +63917, alt: "0917"}
                  responses: {"200": {description: ok}}
            """, CancellationToken.None);
        var endpoint = Assert.Single(spec!.Endpoints);
        TestValues.Filled Fill(string? saved) => TestValues.Fill(spec.Document.RootElement, endpoint.Parameters.RootElement,
            endpoint.RequestBodySchema!.RootElement, saved is null ? null : JsonDocument.Parse(saved).RootElement);

        var filled = Fill(null);
        Assert.Equal(["32", "1"], filled.Parameters.Select(parameter => parameter.Value));
        Assert.Equal("""{"phone":"63917","alt":"0917"}""", JsonSerializer.Serialize(filled.Body));
        Assert.Equal(["32", "63917"], filled.AsText);
        Assert.Equal(["+63917", "032", "01"], new[] { "63917", "32", "1" }.Select(stored => spec.Rewritten[stored]));
        Assert.Equal(3, spec.Rewritten.Count);
        Assert.Empty(Fill("""{"parameters": {"query:area": "032"}, "body": {"phone": "+63917"}}""").AsText);
    }

    [Fact]
    public async Task Builds_a_body_from_property_examples_in_OpenAPI_3_0_too()
    {
        var filled = await FillAsync("""{$ref: "#/components/schemas/Pet"}""",
            """    Pet: {type: object, required: [name], properties: {name: {type: string, example: Rex}}}""", "3.0.3");
        Assert.Equal("""{"name":"Rex"}""", JsonSerializer.Serialize(filled.Body));
    }

    [Fact]
    public async Task Fills_parameters_from_a_list_of_examples()
    {
        var filled = await FillAsync("{type: object, example: {a: 1}}", parameters: """
            [{name: page, in: query, required: true, schema: {type: integer, examples: [7, 8]}},
             {name: city, in: query, required: true, schema: {$ref: "#/components/schemas/City", examples: [Danao]}},
             {name: status, in: query, required: true, schema: {$ref: "#/components/schemas/Status", default: null}},
             {name: X-Tenant, in: header, required: true, schema: {anyOf: [{type: string}, {type: "null"}], examples: [demo]}},
             {name: ids, in: query, required: true, schema: {type: array, items: {type: integer, examples: [1]}}}]
            """.ReplaceLineEndings(""));
        Assert.Equal(["7", "Danao", "open", "demo"], filled.Parameters.Select(parameter => parameter.Value));
        // A list has no single text to send.
        Assert.Equal(["query parameter \"ids\""], filled.Missing);
    }

    [Fact]
    public async Task Schemas_that_would_multiply_without_end_have_no_example()
    {
        // Each uses the next one twice: a billion values from thirty short lines.
        var doubling = string.Join('\n', Enumerable.Range(0, 30).Select(i =>
            """    S0: {type: object, required: [a, b], properties: {a: {$ref: "#/components/schemas/S1"}, b: {$ref: "#/components/schemas/S1"}}}"""
                .Replace("S1", $"S{i + 1}").Replace("S0", $"S{i}"))) + "\n    S30: {type: string, examples: [x]}";
        // Shallow enough for the depth limit to leave it to the size limit.
        Assert.Equal([TestValues.BodyLabel], (await FillAsync("""{$ref: "#/components/schemas/S16"}""", doubling)).Missing);
        Assert.Equal([TestValues.BodyLabel], (await FillAsync("""{$ref: "#/components/schemas/S0"}""", doubling)).Missing);
    }

    [Fact]
    public async Task An_example_nested_as_deep_as_a_document_may_go_still_fits_in_a_body()
    {
        var deep = string.Concat(Enumerable.Repeat("[", 54)) + string.Concat(Enumerable.Repeat("]", 54));
        // Ten objects around it, each a $ref to the next.
        var nested = string.Join('\n', Enumerable.Range(0, 10).Select(i =>
            """    N0: {type: object, required: [a], properties: {a: {$ref: "#/components/schemas/N1"}}}"""
                .Replace("N1", $"N{i + 1}").Replace("N0", $"N{i}"))) + $"\n    N10: {{type: array, examples: [{deep}]}}";
        var filled = await FillAsync("""{$ref: "#/components/schemas/N0"}""", nested);
        Assert.Empty(filled.Missing);
        Assert.Contains(deep, filled.Body!.Value.GetRawText());
    }
}
