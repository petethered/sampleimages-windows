namespace Capture.Core.Tests;

public static class Json
{
    public static string Envelope(string data, int code = 200) =>
        $$"""{"meta":{"code":{{code}},"timestamp":1797273334},"data":{{data}}}""";

    public static string ErrorEnvelope(string type, string message = "message", int code = 400) =>
        $$"""{"meta":{"code":{{code}},"timestamp":1797273334,"errorType":"{{type}}","errorMessage":"{{message}}"},"data":null,"error":"{{message}}"}""";

    public const string Capture = """
        {"publicId":"7fKq2ZxN9mWb4RtY","kind":"screenshot","createdAt":1797273334,"uploadedAt":1797273335,
         "width":800,"height":600,"sizeBytes":1234,"mime":"image/png","shared":false,
         "url":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "shareUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png",
         "privateUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "thumbUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.thumb.webp?t=abc",
         "originalUrl":"https://capture.sampleimages.com/i/7fKq2ZxN9mWb4RtY.png?t=abc",
         "context":{"app":"Terminal","window":null,"url":null,"ocr":"","tags":[],"userTags":[],"notes":"","filename":null}}
        """;
}
