// J6 - Lien MQTT du jumeau Unity : TLS (on vérifie que c'est NOTRE broker) + compte « cobot ».
// Les messages arrivent sur un fil réseau, mais Unity n'accepte ses fonctions que sur le fil principal :
// on les range dans une file, et Update() les distribue (événement MessageRecu).
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using UnityEngine;

public class MqttLink : MonoBehaviour
{
    public string hote = "127.0.0.1";   // et pas "localhost" : Unity essaierait ::1 (IPv6), où le broker n'écoute pas
    public int port = 8883;
    [Tooltip("Compte du broker. Mot de passe : variable d'environnement ERGO_<COMPTE>_PASS, jamais dans le code")]
    public string compte = "cobot";
    public string[] abonnements = { "cobot/cmd", "plan/affectation" };
    public bool journal = true;                           // affiche chaque message reçu dans la Console
    public event Action<string, string> MessageRecu;      // (topic, texte JSON), sur le fil principal Unity
    public bool Connecte => client != null && client.IsConnected;

    IMqttClient client;
    readonly ConcurrentQueue<(string topic, string texte)> recus = new ConcurrentQueue<(string, string)>();

    async void Start()
    {
        string variable = $"ERGO_{compte.ToUpper()}_PASS";
        string mdp = Environment.GetEnvironmentVariable(variable)                                   // terminal / Hub
                  ?? Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User);  // setx (compte Windows)
        if (string.IsNullOrEmpty(mdp))
        {
            Debug.LogError($"MQTT : variable {variable} absente. Définis-la, puis relance Unity Hub et Unity.");
            return;
        }
        // ca.crt = certificat PUBLIC de notre autorité (le même que les services Python)
        var ca = new X509Certificate2(Path.Combine(Application.dataPath, "../../../config/certs/ca.crt"));

        client = new MqttFactory().CreateMqttClient();
        client.ApplicationMessageReceivedAsync += e =>
        {
            recus.Enqueue((e.ApplicationMessage.Topic, e.ApplicationMessage.ConvertPayloadToString()));
            return Task.CompletedTask;                    // fil réseau : on range seulement, on ne touche pas à Unity
        };
        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(hote, port)
            .WithClientId("ergo-unity")
            .WithCredentials(compte, mdp)
            .WithTlsOptions(o => o.UseTls()
                .WithCertificateValidationHandler(e => NotreBroker(e.Certificate, e.SslPolicyErrors, ca)))
            .Build();
        try
        {
            await client.ConnectAsync(options);
            var sub = new MqttFactory().CreateSubscribeOptionsBuilder();
            foreach (var t in abonnements) sub.WithTopicFilter(t, MqttQualityOfServiceLevel.AtLeastOnce);
            await client.SubscribeAsync(sub.Build());
            Debug.Log($"MQTT : connecté en TLS (compte {compte}), abonné à {string.Join(", ", abonnements)}");
        }
        catch (Exception ex)
        {
            Debug.LogError("MQTT : connexion impossible : " + ex.Message);
        }
    }

    void Update()
    {
        while (recus.TryDequeue(out var m))               // fil principal : ici on peut bouger le bras, l'écran...
        {
            if (journal) Debug.Log($"MQTT ← {m.topic} : {m.texte}");
            MessageRecu?.Invoke(m.topic, m.texte);
        }
    }

    public async void Publier(string topic, string texte)
    {
        if (!Connecte) return;
        var msg = new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(texte)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
        try { await client.PublishAsync(msg); }
        catch (Exception ex) { Debug.LogWarning("MQTT : envoi raté : " + ex.Message); }
    }

    // Le serveur doit (1) porter le bon nom (localhost) et (2) avoir un certificat signé par NOTRE autorité.
    static bool NotreBroker(X509Certificate cert, SslPolicyErrors erreurs, X509Certificate2 ca)
    {
        if (cert == null || (erreurs & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
            return false;
        var chaine = new X509Chain();
        chaine.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;               // pas de liste de révocation en local
        chaine.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
        chaine.ChainPolicy.ExtraStore.Add(ca);
        if (!chaine.Build(new X509Certificate2(cert)))
            return false;
        var racine = chaine.ChainElements[chaine.ChainElements.Count - 1].Certificate;
        return racine.Thumbprint == ca.Thumbprint;        // la chaîne remonte bien à NOTRE autorité
    }

    async void OnDestroy()
    {
        if (Connecte) await client.DisconnectAsync();
        client?.Dispose();
    }
}
