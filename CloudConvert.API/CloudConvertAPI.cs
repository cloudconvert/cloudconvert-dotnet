using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CloudConvert.API.Models;
using CloudConvert.API.Models.JobModels;
using CloudConvert.API.Models.TaskModels;

namespace CloudConvert.API
{
  public interface ICloudConvertAPI
  {
    #region Jobs
    Task<ListResponse<JobResponse>> GetAllJobsAsync(JobListFilter jobFilter, CancellationToken cancellationToken = default);
    Task<Response<JobResponse>> CreateJobAsync(JobCreateRequest request, CancellationToken cancellationToken = default);
    Task<Response<JobResponse>> GetJobAsync(string id, CancellationToken cancellationToken = default);
    Task<Response<JobResponse>> WaitJobAsync(string id, CancellationToken cancellationToken = default);
    Task DeleteJobAsync(string id, CancellationToken cancellationToken = default);
    #endregion

    #region Tasks
    Task<ListResponse<TaskResponse>> GetAllTasksAsync(TaskListFilter jobFilter, CancellationToken cancellationToken = default);
    Task<Response<TaskResponse>> CreateTaskAsync<T>(string operation, T request, CancellationToken cancellationToken = default);
    Task<Response<TaskResponse>> GetTaskAsync(string id, string include = null, CancellationToken cancellationToken = default);
    Task<Response<TaskResponse>> WaitTaskAsync(string id, CancellationToken cancellationToken = default);
    Task DeleteTaskAsync(string id, CancellationToken cancellationToken = default);
    #endregion

    Task<string> UploadAsync(string url, byte[] file, string fileName, object parameters, CancellationToken cancellationToken = default);
    Task<string> UploadAsync(string url, Stream file, string fileName, object parameters, CancellationToken cancellationToken = default);
    // Has a default implementation, so existing implementations of this interface still compile.
    Task<string> UploadAsync(string url, Stream file, long contentLength, string fileName, object parameters, CancellationToken cancellationToken = default)
      => UploadAsync(url, file, fileName, parameters, cancellationToken);
    bool ValidateWebhookSignatures(string payloadString, string signature, string signingSecret);
    string CreateSignedUrl(string baseUrl, string signingSecret, JobCreateRequest job, string cacheKey = null);
  }

  public class CloudConvertAPI : ICloudConvertAPI
  {
    readonly string _apiUrl;
    readonly string _apiSyncUrl;

    readonly RestHelper _restHelper;
    readonly string _api_key = "Bearer ";
    private const string SandboxUrlApi = "https://api.sandbox.cloudconvert.com/v2";
    private const string PublicUrlApi = "https://api.cloudconvert.com/v2";
    private const string SandboxUrlSyncApi = "https://sync.api.sandbox.cloudconvert.com/v2";
    private const string PublicUrlSyncApi = "https://sync.api.cloudconvert.com/v2";
    static readonly char[] base64Padding = { '=' };

    internal CloudConvertAPI(RestHelper restHelper, string api_key, bool isSandbox = false)
    {
      _apiUrl = isSandbox ? SandboxUrlApi : PublicUrlApi;
      _apiSyncUrl = isSandbox ? SandboxUrlSyncApi : PublicUrlSyncApi;
      _api_key = $"Bearer {api_key}";
      _restHelper = restHelper;
    }

    public CloudConvertAPI(string api_key, bool isSandbox = false)
      : this(new RestHelper(), api_key, isSandbox)
    {
    }

    public CloudConvertAPI(string url, string api_key)
    {
      _apiUrl = url;
      _api_key = $"Bearer {api_key}";
      _restHelper = new RestHelper();
    }

    private HttpRequestMessage GetRequest(string endpoint, HttpMethod method, object model = null)
    {
      var request = new HttpRequestMessage { RequestUri = new Uri(endpoint), Method = method };

      if (model is not null)
      {
        var content = new StringContent(JsonSerializer.Serialize(model, DefaultJsonSerializerOptions.SerializerOptions), Encoding.UTF8, "application/json");
        request.Content = content;
      }


      request.Headers.Add("Authorization", _api_key);
      request.Headers.Add("User-Agent", "cloudconvert-dotnet/v" + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString() + " (https://github.com/cloudconvert/cloudconvert-dotnet)");

      return request;
    }

    private HttpRequestMessage GetMultipartFormDataRequest(string endpoint, HttpMethod method, HttpContent fileContent, string fileName, Dictionary<string, string> parameters = null)
    {
      var content = new MultipartFormDataContent();
      var request = new HttpRequestMessage { RequestUri = new Uri(endpoint), Method = method, };

      if (parameters is not null)
      {
        foreach (var param in parameters)
        {
          content.Add(new StringContent(param.Value), param.Key);
        }
      }

      fileContent.Headers.Add("Content-Disposition", $"form-data; name=\"file\"; filename=\"{new string(Encoding.UTF8.GetBytes(fileName).Select(b => (char)b).ToArray())}\"");
      content.Add(fileContent);

      request.Content = content;

      return request;
    }

    #region Jobs

    /// <summary>
    /// List all jobs. Requires the task.read scope.
    /// </summary>
    /// <param name="jobFilter"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The list of jobs. You can find details about the job model response in the documentation about the show jobs endpoint.
    /// </returns>
    public Task<ListResponse<JobResponse>> GetAllJobsAsync(JobListFilter jobFilter, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<ListResponse<JobResponse>>(GetRequest($"{_apiUrl}/jobs?filter[status]={jobFilter.Status}&filter[tag]={jobFilter.Tag}&include={jobFilter.Include}&per_page={jobFilter.PerPage}&page={jobFilter.Page}", HttpMethod.Get), cancellationToken);

    /// <summary>
    /// Create a job with one ore more tasks. Requires the task.write scope.
    /// </summary>
    /// <param name="model"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The created job. You can find details about the job model response in the documentation about the show jobs endpoint.
    /// </returns>
    public Task<Response<JobResponse>> CreateJobAsync(JobCreateRequest model, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<Response<JobResponse>>(GetRequest($"{_apiUrl}/jobs", HttpMethod.Post, model), cancellationToken);

    /// <summary>
    /// Show a job. Requires the task.read scope.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public Task<Response<JobResponse>> GetJobAsync(string id, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<Response<JobResponse>>(GetRequest($"{_apiUrl}/jobs/{id}", HttpMethod.Get), cancellationToken);

    /// <summary>
    /// Wait until the job status is finished or error. This makes the request block until the job has been completed. Requires the task.read scope.
    /// 
    /// We do not recommend using this for long running jobs (e.g. video encodings). 
    /// Your system might automatically time out requests if there is not data transferred for a longer time.
    /// In general, please avoid to block your application until a CloudConvert job completes.
    /// There might be cases in which we need to queue your job which results in longer processing times than usual.
    /// Using an asynchronous approach with webhooks is beneficial in such cases.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The finished or failed job, including tasks. You can find details about the job model response in the documentation about the show job endpoint.
    /// </returns>
    public Task<Response<JobResponse>> WaitJobAsync(string id, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<Response<JobResponse>>(GetRequest($"{_apiSyncUrl}/jobs/{id}", HttpMethod.Get), cancellationToken);

    /// <summary>
    /// Delete a job, including all tasks and data. Requires the task.write scope.
    /// Jobs are deleted automatically 24 hours after they have ended.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// An empty response with HTTP Code 204.
    /// </returns>
    public Task DeleteJobAsync(string id, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<object>(GetRequest($"{_apiUrl}/jobs/{id}", HttpMethod.Delete), cancellationToken);

    #endregion

    #region Tasks

    /// <summary>
    /// List all tasks with their status, payload and result. Requires the task.read scope.
    /// </summary>
    /// <param name="taskFilter"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The list of tasks. You can find details about the task model response in the documentation about the show tasks endpoint.
    /// </returns>
    public Task<ListResponse<TaskResponse>> GetAllTasksAsync(TaskListFilter taskFilter, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<ListResponse<TaskResponse>>(GetRequest($"{_apiUrl}/tasks?filter[job_id]={taskFilter.JobId}&filter[status]={taskFilter.Status}&filter[operation]={taskFilter.Operation}&include={taskFilter.Include}&per_page={taskFilter.PerPage}&page={taskFilter.Page}", HttpMethod.Get), cancellationToken);

    /// <summary>
    /// Create task.
    /// </summary>
    /// <typeparam name="T"></typeparam>
    /// <param name="model"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The created task. You can find details about the task model response in the documentation about the show tasks endpoint.
    /// </returns>
    public Task<Response<TaskResponse>> CreateTaskAsync<T>(string operation, T model, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<Response<TaskResponse>>(GetRequest($"{_apiUrl}/{operation}", HttpMethod.Post, model), cancellationToken);

    /// <summary>
    /// Show a task. Requires the task.read scope.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="include"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public Task<Response<TaskResponse>> GetTaskAsync(string id, string include = null, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<Response<TaskResponse>>(GetRequest($"{_apiUrl}/tasks/{id}?include={include}", HttpMethod.Get), cancellationToken);

    /// <summary>
    /// Wait until the task status is finished or error. This makes the request block until the task has been completed. Requires the task.read scope.
    /// 
    /// We do not recommend using this for long running jobs (e.g. video encodings). 
    /// Your system might automatically time out requests if there is not data transferred for a longer time.
    /// In general, please avoid to block your application until a CloudConvert job completes.
    /// There might be cases in which we need to queue your task which results in longer processing times than usual.
    /// Using an asynchronous approach with webhooks is beneficial in such cases.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The finished or failed task. You can find details about the task model response in the documentation about the show tasks endpoint.
    /// </returns>
    public Task<Response<TaskResponse>> WaitTaskAsync(string id, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<Response<TaskResponse>>(GetRequest($"{_apiSyncUrl}/tasks/{id}", HttpMethod.Get), cancellationToken);

    /// <summary>
    /// Delete a task, including all data. Requires the task.write scope.
    /// Tasks are deleted automatically 24 hours after they have ended.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// An empty response with HTTP Code 204.
    /// </returns>
    public Task DeleteTaskAsync(string id, CancellationToken cancellationToken = default)
      => _restHelper.RequestAsync<object>(GetRequest($"{_apiUrl}/tasks/{id}", HttpMethod.Delete), cancellationToken);

    #endregion

    public Task<string> UploadAsync(string url, byte[] file, string fileName, object parameters, CancellationToken cancellationToken)
      => _restHelper.RequestAsync(GetMultipartFormDataRequest(url, HttpMethod.Post, new ByteArrayContent(file), fileName, GetParameters(parameters)), cancellationToken);

    /// <summary>
    /// Upload a file from a stream. The stream is not disposed.
    ///
    /// The upload needs a Content-Length. If the stream is not seekable its length is unknown, and it is
    /// written to a temporary file first, which is deleted after the upload. Use the overload with the
    /// contentLength parameter to avoid that.
    /// </summary>
    /// <param name="url">The URL of the upload form of the import/upload task</param>
    /// <param name="stream">The file, read from the current position of the stream</param>
    /// <param name="fileName"></param>
    /// <param name="parameters">The parameters of the upload form of the import/upload task</param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The response of the storage.
    /// </returns>
    public async Task<string> UploadAsync(string url, Stream stream, string fileName, object parameters, CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(stream);

      if (stream.CanSeek)
      {
        return await UploadStreamAsync(url, new StreamContent(stream), fileName, parameters, cancellationToken).ConfigureAwait(false);
      }

      await using var file = await BufferToTemporaryFileAsync(stream, cancellationToken).ConfigureAwait(false);

      return await UploadStreamAsync(url, new StreamContent(file), fileName, parameters, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Upload a file from a stream of a known length, without buffering it. The stream is not disposed.
    /// </summary>
    /// <param name="url">The URL of the upload form of the import/upload task</param>
    /// <param name="stream">The file, read from the current position of the stream</param>
    /// <param name="contentLength">The exact number of bytes the stream returns. The upload fails if it returns more or less.</param>
    /// <param name="fileName"></param>
    /// <param name="parameters">The parameters of the upload form of the import/upload task</param>
    /// <param name="cancellationToken"></param>
    /// <returns>
    /// The response of the storage.
    /// </returns>
    public Task<string> UploadAsync(string url, Stream stream, long contentLength, string fileName, object parameters, CancellationToken cancellationToken = default)
    {
      ArgumentNullException.ThrowIfNull(stream);
      ArgumentOutOfRangeException.ThrowIfNegative(contentLength);

      return UploadStreamAsync(url, new KnownLengthStreamContent(stream, contentLength), fileName, parameters, cancellationToken);
    }

    private Task<string> UploadStreamAsync(string url, HttpContent content, string fileName, object parameters, CancellationToken cancellationToken)
      => _restHelper.RequestAsync(GetMultipartFormDataRequest(url, HttpMethod.Post, content, fileName, GetParameters(parameters)), cancellationToken);

    private static async Task<FileStream> BufferToTemporaryFileAsync(Stream stream, CancellationToken cancellationToken)
    {
      FileStream file = null;

      try
      {
        // GetTempFileName creates the file, on Unix only accessible by the current user
        file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

        await stream.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        file.Position = 0;

        return file;
      }
      catch (Exception exc)
      {
        if (file is not null)
        {
          await file.DisposeAsync().ConfigureAwait(false);
        }

        // As the errors of the upload itself, see WebApiHandler
        throw new WebApiException($"Buffering the stream to a temporary file failed: {exc.Message} The length of the stream is unknown, pass contentLength to upload it without buffering.", exc);
      }
    }

    public string CreateSignedUrl(string baseUrl, string signingSecret, JobCreateRequest job, string cacheKey = null)
    {
      var jobJson = JsonSerializer.Serialize(job, DefaultJsonSerializerOptions.SerializerOptions);
      var base64Job = Convert.ToBase64String(Encoding.ASCII.GetBytes(jobJson))
          .TrimEnd(base64Padding)
          .Replace('+', '-')
          .Replace('/', '_');

      var builder = new StringBuilder(baseUrl)
          .Append("?job=")
          .Append(base64Job);

      if (cacheKey is not null)
      {
        builder.Append("&cache_key=").Append(cacheKey);
      }

      var urlWithoutSignature = builder.ToString();
      var signature = HashHMAC(signingSecret, urlWithoutSignature);

      return builder.Append("&s=").Append(signature).ToString();
    }

    public bool ValidateWebhookSignatures(string payloadString, string signature, string signingSecret)
    {
      string hashHMAC = HashHMAC(signingSecret, payloadString);

      return hashHMAC == signature;
    }

    private static string HashHMAC(string key, string message)
    {
      using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(key));
      var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(message));
      return BitConverter.ToString(hash).Replace("-", "").ToLower();
    }

    private Dictionary<string, string> GetParameters(object parameters)
    {
      var dictionaryParameters = new Dictionary<string, string>();

      if (parameters is JsonElement jsonElement)
      {
        foreach (JsonProperty prop in jsonElement.EnumerateObject())
        {
          dictionaryParameters[prop.Name] = prop.Value.GetString();
        }
      }

      return dictionaryParameters;
    }
  }
}
