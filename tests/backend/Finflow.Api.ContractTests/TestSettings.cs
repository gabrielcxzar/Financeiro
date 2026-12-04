namespace Finflow.Api.ContractTests;

internal sealed class TestSettings
{
    public string BaseUrl { get; }
    public string Email { get; }
    public string Password { get; }
    public string Name { get; }
    public string QaProof { get; }

    private TestSettings(string baseUrl, string email, string password, string name, string qaProof)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        Email = email;
        Password = password;
        Name = name;
        QaProof = qaProof;
    }

    public static TestSettings Load()
    {
        string Read(string key)
        {
            var value = Environment.GetEnvironmentVariable(key);
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException($"Variavel de ambiente obrigatoria ausente: {key}");
            }

            return value;
        }

        var baseUrl = Read("FINFLOW_TEST_BASE_URL");
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp
            || uri.Host != "127.0.0.1" || uri.AbsolutePath != "/" || uri.Query.Length != 0
            || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new InvalidOperationException("Contratos HTTP exigem uma API QA com endereço HTTP em 127.0.0.1.");

        var email = Read("FINFLOW_TEST_EMAIL");
        if (!email.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Contratos HTTP exigem uma conta sintética com domínio .invalid.");

        var proof = Read("FINFLOW_LOCAL_QA_PROOF");
        if (!Guid.TryParseExact(proof, "N", out _))
            throw new InvalidOperationException("Identificação de QA inválida.");

        return new TestSettings(
            baseUrl,
            email,
            Read("FINFLOW_TEST_PASSWORD"),
            Environment.GetEnvironmentVariable("FINFLOW_TEST_NAME") ?? "QA Finflow",
            proof);
    }
}

