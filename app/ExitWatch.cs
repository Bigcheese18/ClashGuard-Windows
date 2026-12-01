namespace ClashGuard
{
    enum ExitEvent { None, Recorded, Unconfirmed, Reverted, Changed, ChangedExpected }

    /// <summary>
    /// Follows the overseas exit IP between checks. The first IP is only recorded. A new
    /// one counts once the next check sees it too (one odd answer is not a change); while
    /// 管理节点 is switching (<c>expected</c>) it counts at once and is no surprise.
    /// </summary>
    sealed class ExitWatch
    {
        public string LastIp, LastCountry = "";
        public string Candidate;
        // The IP before the last change, for the message.
        public string PrevIp, PrevCountry = "";

        public ExitEvent Observe(string ip, string country, bool expected)
        {
            if (string.IsNullOrEmpty(ip)) return ExitEvent.None;
            if (LastIp == null)
            {
                LastIp = ip;
                LastCountry = country ?? "";
                Candidate = null;
                return ExitEvent.Recorded;
            }
            if (ip == LastIp)
            {
                bool was = Candidate != null;
                Candidate = null;
                return was ? ExitEvent.Reverted : ExitEvent.None;
            }
            if (!expected && ip != Candidate)
            {
                Candidate = ip;
                return ExitEvent.Unconfirmed;
            }
            PrevIp = LastIp;
            PrevCountry = LastCountry;
            LastIp = ip;
            LastCountry = country ?? "";
            Candidate = null;
            return expected ? ExitEvent.ChangedExpected : ExitEvent.Changed;
        }
    }
}
