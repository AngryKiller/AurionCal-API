namespace AurionCal.Api.Enums;

/// <summary>
/// Why a planning refresh failed. Only credential failures can lead to an email, so that an outage
/// of Mauria or Aurion does not tell every user that their password is wrong.
/// </summary>
public enum RefreshFailureKind
{
    /// <summary>Mauria reached Aurion and answered that the login did not work (password changed or reset).</summary>
    Credentials,

    /// <summary>Mauria or Aurion could not be reached or answered with something unusable.</summary>
    Technical,

    /// <summary>A problem on our side: unknown school, stored password that cannot be decrypted...</summary>
    Internal
}
