namespace VpnHood.AppLogic.Stores.GooglePlay.Billing;

// The native side of a billing connection: Play's clients, each with a listener of its own, their connects and their
// ends
internal interface IBillingClientSource<TClient>
{
    // a new client, whose purchases' answers come to a listener of its own
    TClient Create();

    bool IsReady(TClient client);

    // ends once connected, fails with the store's refusal, or never ends, as where Play never answers
    Task Connect(TClient client);

    // ends and disposes a client no request takes again; it throws nothing
    void Retire(TClient client);
}
