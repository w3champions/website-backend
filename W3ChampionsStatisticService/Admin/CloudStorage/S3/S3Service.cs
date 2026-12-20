using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using W3C.Contracts.Admin.CloudStorage;
using Amazon.S3;
using Amazon.Runtime;
using Amazon.S3.Model;
using W3C.Domain.Tracing;

namespace W3ChampionsStatisticService.Admin.CloudStorage.S3;

[Trace]
public class S3Service : IS3Service
{
    private readonly string S3BucketName = Environment.GetEnvironmentVariable("S3_BUCKET_NAME") ?? "";
    private readonly string S3AccessKey = Environment.GetEnvironmentVariable("S3_ACCESS_KEY") ?? "";
    private readonly string S3SecretKey = Environment.GetEnvironmentVariable("S3_SECRET_KEY") ?? "";
    private readonly string S3Endpoint = Environment.GetEnvironmentVariable("S3_ENDPOINT") ?? "";
    private readonly string S3Prefix = Environment.GetEnvironmentVariable("S3_PREFIX") ?? "";

    // The endpoint is an S3-compatible provider, not AWS. AWS SDK v4 sends the newer data-integrity checksums
    // (CRC32 trailers) on every request by default, which many S3-compatible services reject, so they are only
    // calculated and validated when an operation requires them (the behaviour of the v3 SDK this replaced).
    private AmazonS3Client CreateClient()
    {
        AmazonS3Config config = new()
        {
            ServiceURL = S3Endpoint,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        return new AmazonS3Client(S3AccessKey, S3SecretKey, config);
    }

    public async Task<List<CloudFile>> ListFiles()
    {
        using var client = CreateClient();
        ListObjectsRequest listObjectsRequest = new()
        {
            BucketName = S3BucketName,
            Prefix = S3Prefix
        };
        ListObjectsResponse listObjectsResponse = await client.ListObjectsAsync(listObjectsRequest);
        // AWS SDK v4 leaves collections and numeric/date properties null when the provider omits them.
        return (listObjectsResponse.S3Objects ?? []).Select(x => new CloudFile
        {
            Name = x.Key.Substring(x.Key.LastIndexOf('/') + 1), // Do not include the prefix
            Size = (x.Size ?? 0) / 1024, // Retained for existing clients.
            SizeBytes = x.Size ?? 0,
            LastModified = x.LastModified ?? default,
            PreviewPath = GetPreviewPath(x.Key),
        }).ToList();
    }

    // The website's public resource URL already selects the prod/test integration root.
    internal static string GetPreviewPath(string key)
    {
        const string marker = "integration/";
        var index = key.IndexOf(marker, StringComparison.Ordinal);
        return index >= 0 ? key.Substring(index + marker.Length) : null;
    }

    public async Task UploadFile([NoTrace] UploadFileRequest file)
    {
        using var client = CreateClient();
        byte[] bytes = Convert.FromBase64String(file.Content);
        PutObjectRequest putObjectRequest = new()
        {
            BucketName = S3BucketName,
            Key = $"{S3Prefix}{file.Name}",
            CannedACL = S3CannedACL.PublicRead,
            DisablePayloadSigning = true,
            ContentType = file.ImageContentType(),
        };
        using var ms = new MemoryStream(bytes);
        putObjectRequest.InputStream = ms;
        PutObjectResponse response = await client.PutObjectAsync(putObjectRequest);
    }

    public async Task<byte[]> DownloadFile(string fileName)
    {
        using var client = CreateClient();
        MemoryStream ms = null;

        GetObjectRequest getObjectRequest = new()
        {
            BucketName = S3BucketName,
            Key = $"{S3Prefix}{fileName}"
        };
        using (var response = await client.GetObjectAsync(getObjectRequest))
        {
            if (response.HttpStatusCode == HttpStatusCode.OK)
            {
                using (ms = new MemoryStream())
                {
                    await response.ResponseStream.CopyToAsync(ms);
                }
            }
        }

        if (ms is null || ms.ToArray().Length == 0)
        {
            throw new FileNotFoundException($"The file {fileName} was not found.");
        }
        return ms.ToArray();
    }

    public async Task DeleteFile(string fileName)
    {
        using var client = CreateClient();
        await client.DeleteObjectAsync(S3BucketName, $"{S3Prefix}{fileName}");
    }
}
