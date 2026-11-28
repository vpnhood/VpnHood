using System.Net;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.Test.Dom;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppLogic.App.Utils;
using VpnHood.AppLogic.App.Services.Proxies;
using VpnHood.Net.Toolkit.Generics;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Net.Proxies.HttpProxyServers;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Net.Proxies.Socks5ProxyServers;
using VpnHood.Net.Toolkit.Utils;
using ProxyEndPoint = VpnHood.AppLogic.Api.Proxies.ProxyEndPoint;
using ProxyProtocol = VpnHood.AppLogic.Api.Proxies.ProxyProtocol;
using ProxyAutoUpdateOptions = VpnHood.AppLogic.Api.Settings.ProxyAutoUpdateOptions;
using VpnHood.Test;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class ProxyEndPointServiceTest : TestAppBase
{
    // every endpoint, as the proxy page lists them, under the test's token
    private Task<ListResult<AppProxyEndPointInfo>> ListProxies(AppProxyEndPointService proxyEndPointService)
    {
        return proxyEndPointService.ListProxies(search: null, includeSucceeded: true, includeFailed: true,
            includeUnknown: true, includeDisabled: true, recordIndex: null, recordCount: null, TestCt);
    }

    [TestMethod]
    public async Task List()
    {
        // create a local HTTP proxy using HttpProxyServer
        using var httpProxyServer = new HttpProxyServer(new HttpProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        httpProxyServer.Start();

        // create server
        await using var dom = await AppClientServerDom.CreateWithNullCapture(TestAppHelper);

        // set proxy settings to use the local HTTP proxy
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };
        await dom.App.AppServices.ProxyEndPointService.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Http,
            Host = httpProxyServer.ListenerEndPoint.Address.ToString(),
            Port = httpProxyServer.ListenerEndPoint.Port
        }, TestCt);

        await dom.App.Connect(AppUiContext.Context, connectOptions: null, TestCt);
        await dom.App.WaitForState(AppConnectionState.Connected, TestCt);

        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Address.ToString(), endPointInfos[0].EndPoint.Host);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Port, endPointInfos[0].EndPoint.Port);
    }

    [TestMethod]
    public async Task Restore_last_NodeInfo_then_clear()
    {
        // create a local HTTP proxy using HttpProxyServer
        using var httpProxyServer = new HttpProxyServer(new HttpProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        httpProxyServer.Start();

        // create server
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.DebugData1 += " " + DebugCommands.NoChannelReuse;

        // set proxy settings to use the local HTTP proxy
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };
        await dom.App.AppServices.ProxyEndPointService.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Http,
            Host = httpProxyServer.ListenerEndPoint.Address.ToString(),
            Port = httpProxyServer.ListenerEndPoint.Port
        }, TestCt);

        await dom.App.Connect(AppUiContext.Context, connectOptions: null, TestCt);
        await dom.App.WaitForState(AppConnectionState.Connected, TestCt);
        await TestHelper.Test_Https();

        // make sure new status is fetched from core
        await dom.App.ForceUpdateState(TestCt);
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Address.ToString(), endPointInfos[0].EndPoint.Host);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Port, endPointInfos[0].EndPoint.Port);
        Assert.IsGreaterThan(0, endPointInfos[0].Status.SucceededCount);
        var lastSucceededCount = endPointInfos[0].Status.SucceededCount;

        // disconnect 
        await dom.App.Disconnect();
        await dom.App.ForceUpdateState(TestCt);
        endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Address.ToString(), endPointInfos[0].EndPoint.Host);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Port, endPointInfos[0].EndPoint.Port);
        Assert.IsGreaterThanOrEqualTo(lastSucceededCount, endPointInfos[0].Status.SucceededCount);
        lastSucceededCount = endPointInfos[0].Status.SucceededCount;

        // reconnect and make sure status is restored
        await dom.App.Connect(AppUiContext.Context, connectOptions: null, TestCt);
        await dom.App.WaitForState(AppConnectionState.Connected, TestCt);
        await dom.App.ForceUpdateState(TestCt);
        endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Address.ToString(), endPointInfos[0].EndPoint.Host);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Port, endPointInfos[0].EndPoint.Port);
        Assert.IsGreaterThanOrEqualTo(lastSucceededCount, endPointInfos[0].Status.SucceededCount);

        // use more connection
        await TestAppHelper.Test_Https();
        await TestAppHelper.Test_Https();
        await dom.App.ForceUpdateState(TestCt);

        // clear status
        await dom.App.AppServices.ProxyEndPointService.ResetStates(TestCt);
        await dom.App.ForceUpdateState(TestCt);
        endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Address.ToString(), endPointInfos[0].EndPoint.Host);
        Assert.AreEqual(httpProxyServer.ListenerEndPoint.Port, endPointInfos[0].EndPoint.Port);
        Assert.AreEqual(0, endPointInfos[0].Status.SucceededCount);
    }

    [TestMethod]
    public async Task Update_single_proxy_endpoint()
    {
        // add 10 random endpoints
        var endpoints = new List<ProxyEndPoint>();
        for (var i = 0; i < 10; i++) {
            endpoints.Add(new ProxyEndPoint {
                Protocol = ProxyProtocol.Socks5,
                Host = $"proxy{i}.example.com",
                Port = 1080 + i
            });
        }

        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };
        var added = new List<AppProxyEndPointInfo>();
        foreach (var proxyEndPoint in endpoints)
            added.Add(await dom.App.AppServices.ProxyEndPointService.Add(proxyEndPoint, TestCt));

        // update endpoint[2]
        var newNode = new ProxyEndPoint {
            Protocol = ProxyProtocol.Http,
            Host = $"proxy{1000}.example.com",
            Port = 1080
        };
        var updatedNode = await dom.App.AppServices.ProxyEndPointService.Update(added[2].EndPoint.Id, newNode, TestCt);
        var updatedNodes = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(10, updatedNodes);
        Assert.HasCount(0, updatedNodes.Where(x => x.EndPoint.Id == added[2].EndPoint.Id));
        Assert.AreEqual(updatedNodes.Single(x => x.EndPoint.Id == updatedNode.EndPoint.Id).EndPoint.Host,
            updatedNode.EndPoint.Host);
    }

    [TestMethod]
    public async Task Duplicate_proxy_should_be_removed()
    {
        // add 10 random endpoints
        var endpoints = new List<ProxyEndPoint>();
        for (var i = 0; i < 10; i++) {
            endpoints.Add(new ProxyEndPoint {
                Protocol = ProxyProtocol.Socks5,
                Host = $"proxy{i}.example.com",
                Port = 1080 + i
            });
        }

        // add a duplicate of the first endpoint
        endpoints.Add(endpoints[0]);

        // create the client
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };
        var added = new List<AppProxyEndPointInfo>();
        foreach (var proxyEndPoint in endpoints)
            added.Add(await dom.App.AppServices.ProxyEndPointService.Add(proxyEndPoint, TestCt));

        // check that duplicate is removed
        var updatedNodes = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(10, updatedNodes);
        Assert.HasCount(1, updatedNodes.Where(n => n.EndPoint.Id == added[0].EndPoint.Id));
    }

    [TestMethod]
    public async Task CRUD_single()
    {
        var endpoints = new List<ProxyEndPoint>();
        for (var i = 0; i < 10; i++) {
            endpoints.Add(new ProxyEndPoint {
                Protocol = ProxyProtocol.Socks5,
                Host = $"proxy{i}.example.com",
                Port = 1080 + i
            });
        }

        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };
        var added = new List<AppProxyEndPointInfo>();
        foreach (var proxyEndPoint in endpoints)
            added.Add(await dom.App.AppServices.ProxyEndPointService.Add(proxyEndPoint, TestCt));

        // Get
        var proxyEndPointInfo = await dom.App.AppServices.ProxyEndPointService.Get(added.First().EndPoint.Id, TestCt);
        Assert.AreEqual(added.First().EndPoint.Id, proxyEndPointInfo.EndPoint.Id);
        Assert.AreEqual(endpoints.First().Host, proxyEndPointInfo.EndPoint.Host);

        // add a new endpoint
        var newNode = new ProxyEndPoint {
            Protocol = ProxyProtocol.Http,
            Host = $"proxy{1000}.example.com",
            Port = 1080
        };
        var newNodeInfo = await dom.App.AppServices.ProxyEndPointService.Add(newNode, TestCt);
        var updatedNodes = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(11, updatedNodes);
        Assert.HasCount(1, updatedNodes.Where(x => x.EndPoint.Id == newNodeInfo.EndPoint.Id).ToArray());

        // add same but should be duplicated
        await dom.App.AppServices.ProxyEndPointService.Add(newNode, TestCt);
        updatedNodes = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(11, updatedNodes);
        Assert.HasCount(1, updatedNodes.Where(x => x.EndPoint.Id == newNodeInfo.EndPoint.Id).ToArray());

        // update endpoint[2]
        newNode = new ProxyEndPoint {
            Protocol = ProxyProtocol.Http,
            Host = $"proxy{2000}.example.com",
            Port = 2080
        };
        newNodeInfo = await dom.App.AppServices.ProxyEndPointService.Update(added[2].EndPoint.Id, newNode, TestCt);
        updatedNodes = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(11, updatedNodes);
        Assert.HasCount(0, updatedNodes.Where(x => x.EndPoint.Id == added[2].EndPoint.Id));
        Assert.AreEqual(updatedNodes.Single(x => x.EndPoint.Id == newNodeInfo.EndPoint.Id).EndPoint.Host,
            newNodeInfo.EndPoint.Host);

        // check infos
        var updatedAppNodes = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(11, updatedAppNodes);
        Assert.HasCount(1, updatedAppNodes.Where(x => x.EndPoint.Id == newNodeInfo.EndPoint.Id));

        // delete endpoint[5]
        await dom.App.AppServices.ProxyEndPointService.Delete(added[5].EndPoint.Id, TestCt);
        updatedAppNodes = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(10, updatedAppNodes);
        Assert.HasCount(0, updatedAppNodes.Where(x => x.EndPoint.Id == added[5].EndPoint.Id));
    }

    [TestMethod]
    public Task GetNodeInfos()
    {
        // dummy test as vs2022 keep showing this test in test view
        // will clear later
        return Task.CompletedTask;
    }


    [TestMethod]
    public async Task Get_device_proxy()
    {
        await using var dom = await AppClientServerDom.CreateWithNullCapture(TestAppHelper);
        var deviceUiProvider = (TestDeviceUiProvider)dom.App.Services.DeviceUiProvider;
        deviceUiProvider.DeviceProxySettings = new DeviceProxySettings {
            ProxyUrl = new Uri("http://foo.local")
        };

        dom.App.UserSettings.ProxySettings.Mode = AppProxyMode.NoProxy;
        Assert.IsFalse(dom.App.State.IsProxyEndPointActive);

        var deviceProxy = dom.App.AppServices.ProxyEndPointService.GetDeviceProxy();
        Assert.IsNotNull(deviceProxy);
        Assert.AreEqual(deviceUiProvider.DeviceProxySettings.ProxyUrl.Host, deviceProxy.EndPoint.Host);
        Assert.IsFalse(dom.App.State.IsProxyEndPointActive);

        // set proxy options to use device proxy; it travels as a single inline proxy, not via the store
        dom.App.UserSettings.ProxySettings.Mode = AppProxyMode.Device;
        Assert.IsTrue(dom.App.State.IsProxyEndPointActive);
        var proxyOptions = await dom.App.AppServices.ProxyEndPointService.GetProxyOptions(TestCt);
        Assert.AreEqual(ProxyMode.Simple, proxyOptions.Mode);
        Assert.AreEqual(deviceProxy.EndPoint.Id, proxyOptions.ProxyEndPoint?.Id);

        // disable proxy
        dom.App.UserSettings.ProxySettings.Mode = AppProxyMode.NoProxy;
        Assert.IsFalse(dom.App.State.IsProxyEndPointActive);
        proxyOptions = await dom.App.AppServices.ProxyEndPointService.GetProxyOptions(TestCt);
        Assert.AreEqual(ProxyMode.None, proxyOptions.Mode);
        Assert.IsNull(proxyOptions.ProxyEndPoint);
    }

    // Manual proxies with none in the list and no URL to download one: the app asked for no proxy, and the VPN went
    // straight to its server
    [TestMethod]
    public async Task Manual_proxies_with_none_listed_still_take_the_proxy_connector()
    {
        await using var dom = await AppClientServerDom.CreateWithNullCapture(TestAppHelper);
        dom.App.UserSettings.ProxySettings.Mode = AppProxyMode.Manual;
        dom.App.UserSettings.ProxySettings.AutoUpdateOptions.Url = null;

        var proxyOptions = await dom.App.AppServices.ProxyEndPointService.GetProxyOptions(TestCt);
        Assert.AreEqual(ProxyMode.Managed, proxyOptions.Mode);
        Assert.IsTrue(dom.App.State.IsProxyEndPointActive, "The main screen shows no proxies in use.");
    }

    [TestMethod]
    public async Task Connect()
    {
        // create a local SOCKS5 proxy using Socks5ProxyServer
        using var socks5ProxyServer = new Socks5ProxyServer(new Socks5ProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        socks5ProxyServer.Start();

        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);

        // add proxy
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };
        var proxyEndPoint = new ProxyEndPoint {
            Port = socks5ProxyServer.ListenerEndPoint.Port,
            Host = socks5ProxyServer.ListenerEndPoint.Address.ToString(),
            Protocol = ProxyProtocol.Socks5
        };
        await dom.App.AppServices.ProxyEndPointService.Add(proxyEndPoint, TestCt);

        // connect
        await dom.App.Connect(AppUiContext.Context, connectOptions: null, TestCt);
        await TestHelper.Test_Https();

        // get info
        await dom.App.ForceUpdateState(TestCt);
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.IsGreaterThan(0, endPointInfos[0].Status.SucceededCount);
    }

    [TestMethod]
    public async Task Delete_while_connected_is_not_resurrected_by_core()
    {
        // create a local SOCKS5 proxy using Socks5ProxyServer
        using var socks5ProxyServer = new Socks5ProxyServer(new Socks5ProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        socks5ProxyServer.Start();

        // create app; its connect first waits about 2 seconds for Windows to refuse the unreachable endpoint below,
        // which leaves too little of the tests' 5 seconds for the connect itself on a busy machine
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.ConnectTimeout = TimeSpan.FromSeconds(30);
        await using var dom = await AppClientServerDom.Create(TestAppHelper, appOptions: appOptions);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };

        // the service assigns the id from the normalized endpoint, so keep what Add returns
        var workingProxy = (await dom.App.AppServices.ProxyEndPointService.Add(new ProxyEndPoint {
            Port = socks5ProxyServer.ListenerEndPoint.Port,
            Host = socks5ProxyServer.ListenerEndPoint.Address.ToString(),
            Protocol = ProxyProtocol.Socks5
        }, TestCt)).EndPoint;
        var extraProxy = (await dom.App.AppServices.ProxyEndPointService.Add(new ProxyEndPoint {
            Port = 1, // unreachable
            Host = "127.0.0.1",
            Protocol = ProxyProtocol.Socks5
        }, TestCt)).EndPoint;

        // connect
        await dom.App.Connect(AppUiContext.Context, connectOptions: null, TestCt);
        await dom.App.WaitForState(AppConnectionState.Connected, TestCt);

        // delete the extra endpoint while the core session is live, then force a core status flush;
        // the flush is UPDATE-only and must not bring the deleted row back
        await dom.App.AppServices.ProxyEndPointService.Delete(extraProxy.Id, TestCt);
        await dom.App.ForceUpdateState(TestCt);

        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual(workingProxy.Id, endPointInfos[0].EndPoint.Id);
    }

    [TestMethod]
    public async Task Expect_UnreachableProxyException()
    {
        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);

        // add proxy
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };
        var proxyEndPoint = new ProxyEndPoint {
            Port = 900,
            Host = "localhost",
            Protocol = ProxyProtocol.Socks5
        };
        await dom.App.AppServices.ProxyEndPointService.Add(proxyEndPoint, TestCt);

        // connect
        await Assert.ThrowsAsync<UnreachableProxyServerException>(() => dom.App.Connect(AppUiContext.Context, connectOptions: null, TestCt));

        // get info
        await dom.App.ForceUpdateState(TestCt);
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.AreEqual(0, endPointInfos[0].Status.SucceededCount);
        Assert.IsGreaterThan(0, endPointInfos[0].Status.FailedCount);
    }

    [TestMethod]
    public async Task DeleteAll()
    {
        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };

        // add 10 proxy endpoints
        var endpoints = new List<ProxyEndPoint>();
        for (var i = 0; i < 10; i++) {
            endpoints.Add(new ProxyEndPoint {
                Protocol = ProxyProtocol.Socks5,
                Host = $"proxy{i}.example.com",
                Port = 1080 + i
            });
        }

        foreach (var proxyEndPoint in endpoints)
            await dom.App.AppServices.ProxyEndPointService.Add(proxyEndPoint, TestCt);

        // verify endpoints are added
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(10, endPointInfos);

        // delete all endpoints
        await dom.App.AppServices.ProxyEndPointService.DeleteAll(null, TestCt);

        // verify all endpoints are deleted
        endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(0, endPointInfos);

        // Manual proxies stay on with none listed: the VPN connects through the list or not at all
        Assert.IsTrue(dom.App.State.IsProxyEndPointActive);
    }

    [TestMethod]
    public async Task Import_single_proxy()
    {
        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };

        // import a single proxy
        var proxyText = "socks5://proxy.example.com:1080";
        await dom.App.AppServices.ProxyEndPointService.Import(proxyText, TestCt);

        // verify proxy is imported
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual("proxy.example.com", endPointInfos[0].EndPoint.Host);
        Assert.AreEqual(1080, endPointInfos[0].EndPoint.Port);
        Assert.AreEqual(ProxyProtocol.Socks5, endPointInfos[0].EndPoint.Protocol);
    }

    [TestMethod]
    public async Task Import_multiple_proxies()
    {
        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };

        // import multiple proxies with various formats
        var proxyText = @"
            socks5://proxy1.example.com:1080
            http://proxy2.example.com:8080
            socks5://user:pass@proxy3.example.com:1081
            http://proxy4.example.com:3128";
        await dom.App.AppServices.ProxyEndPointService.Import(proxyText, TestCt);

        // verify all proxies are imported
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(4, endPointInfos);

        // verify first proxy
        var proxy1 = endPointInfos.First(n => n.EndPoint.Host == "proxy1.example.com");
        Assert.IsNotNull(proxy1);
        Assert.AreEqual(1080, proxy1.EndPoint.Port);
        Assert.AreEqual(ProxyProtocol.Socks5, proxy1.EndPoint.Protocol);

        // verify second proxy
        var proxy2 = endPointInfos.First(n => n.EndPoint.Host == "proxy2.example.com");
        Assert.IsNotNull(proxy2);
        Assert.AreEqual(8080, proxy2.EndPoint.Port);
        Assert.AreEqual(ProxyProtocol.Http, proxy2.EndPoint.Protocol);

        // verify third proxy with authentication
        var proxy3 = endPointInfos.First(n => n.EndPoint.Host == "proxy3.example.com");
        Assert.IsNotNull(proxy3);
        Assert.AreEqual(1081, proxy3.EndPoint.Port);
        Assert.AreEqual(ProxyProtocol.Socks5, proxy3.EndPoint.Protocol);
        Assert.AreEqual("user", proxy3.EndPoint.Username);
        Assert.AreEqual("pass", proxy3.EndPoint.Password);

        // verify fourth proxy
        var proxy4 = endPointInfos.First(n => n.EndPoint.Host == "proxy4.example.com");
        Assert.IsNotNull(proxy4);
        Assert.AreEqual(3128, proxy4.EndPoint.Port);
        Assert.AreEqual(ProxyProtocol.Http, proxy4.EndPoint.Protocol);
    }

    [TestMethod]
    public async Task Import_with_existing_proxies()
    {
        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };

        // add some existing proxies
        await dom.App.AppServices.ProxyEndPointService.Add(new ProxyEndPoint {
            Protocol = ProxyProtocol.Http,
            Host = "existing.example.com",
            Port = 8080
        }, TestCt);

        // verify existing proxy
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);

        // import new proxies
        var proxyText = @"
            socks5://proxy1.example.com:1080
            http://proxy2.example.com:8080
         ";
        await dom.App.AppServices.ProxyEndPointService.Import(proxyText, TestCt);

        // verify both existing and imported proxies
        endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(3, endPointInfos);
        Assert.HasCount(1, endPointInfos.Where(n => n.EndPoint.Host == "existing.example.com"));
        Assert.HasCount(1, endPointInfos.Where(n => n.EndPoint.Host == "proxy1.example.com"));
        Assert.HasCount(1, endPointInfos.Where(n => n.EndPoint.Host == "proxy2.example.com"));
    }

    [TestMethod]
    public async Task Import_duplicate_proxies_should_not_duplicate()
    {
        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual
        };

        // import proxies
        var proxyText = "socks5://proxy.example.com:1080";
        await dom.App.AppServices.ProxyEndPointService.Import(proxyText, TestCt);

        // verify proxy is imported
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        var firstNodeId = endPointInfos[0].EndPoint.Id;

        // import the same proxy again
        await dom.App.AppServices.ProxyEndPointService.Import(proxyText, TestCt);

        // verify no duplicate is created
        endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(1, endPointInfos);
        Assert.AreEqual(firstNodeId, endPointInfos[0].EndPoint.Id);
    }

    [TestMethod]
    public async Task Update_by_remote_url_core()
    {
        // run two socks5 and http proxy servers locally
        using var socks5ProxyServer = new Socks5ProxyServer(new Socks5ProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        socks5ProxyServer.Start();
        var socks5Ep = socks5ProxyServer.ListenerEndPoint;

        using var httpProxyServer = new HttpProxyServer(new HttpProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        httpProxyServer.Start();
        var httpEp = httpProxyServer.ListenerEndPoint;

        // add our proxy endpoints to a remote file content
        var proxyListContent =
            $"socks5://{socks5Ep}\r\n" +
            $"http://{httpEp}\r\n";
        TestAppHelper.WebServer.FileContent1 = proxyListContent;

        // create app; null capture keeps the test independent of the WinDivert driver
        await using var dom = await AppClientServerDom.CreateWithNullCapture(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual,
            AutoUpdateOptions = new ProxyAutoUpdateOptions {
                Url = dom.TestAppHelper.WebServer.LocalEps.HttpUrl1,
                Interval = TimeSpan.FromMinutes(1)
            }
        };

        // connect
        await dom.App.Connect(AppUiContext.Context, connectOptions: null, TestCt);

        // the core downloads and merges the list in the background; wait until it lands in the db
        await VhTestUtil.AssertEqualsWait(2, async () =>
            (await ListProxies(dom.App.AppServices.ProxyEndPointService)).TotalCount, cancellationToken: TestCt);

        // check is proxies are added
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(2, endPointInfos);
        Assert.HasCount(1,
            endPointInfos.Where(n => n.EndPoint.Protocol == ProxyProtocol.Socks5 && n.EndPoint.Port == socks5Ep.Port));
        Assert.HasCount(1,
            endPointInfos.Where(n => n.EndPoint.Protocol == ProxyProtocol.Http && n.EndPoint.Port == httpEp.Port));
    }

    [TestMethod]
    public async Task Update_by_remote_url_instance()
    {
        // run two socks5 and http proxy servers locally
        using var socks5ProxyServer = new Socks5ProxyServer(new Socks5ProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        socks5ProxyServer.Start();
        var socks5Ep = socks5ProxyServer.ListenerEndPoint;

        using var httpProxyServer = new HttpProxyServer(new HttpProxyServerOptions {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0)
        });
        httpProxyServer.Start();
        var httpEp = httpProxyServer.ListenerEndPoint;

        // add our proxy endpoints to a remote file content
        var proxyListContent =
            $"socks5://{socks5Ep}\r\n" +
            $"http://{httpEp}\r\n";
        TestAppHelper.WebServer.FileContent1 = proxyListContent;

        // create app
        await using var dom = await AppClientServerDom.Create(TestAppHelper);
        dom.App.UserSettings.ProxySettings = new AppProxySettings {
            Mode = AppProxyMode.Manual,
            AutoUpdateOptions = new ProxyAutoUpdateOptions {
                Url = dom.TestAppHelper.WebServer.LocalEps.HttpUrl1,
                Interval = TimeSpan.FromMinutes(1)
            }
        };

        // check is proxies are added
        await dom.App.AppServices.ProxyEndPointService.ReloadUrl(TestCt);
        var endPointInfos = (await ListProxies(dom.App.AppServices.ProxyEndPointService)).Items;
        Assert.HasCount(2, endPointInfos);
        Assert.HasCount(1,
            endPointInfos.Where(n => n.EndPoint.Protocol == ProxyProtocol.Socks5 && n.EndPoint.Port == socks5Ep.Port));
        Assert.HasCount(1,
            endPointInfos.Where(n => n.EndPoint.Protocol == ProxyProtocol.Http && n.EndPoint.Port == httpEp.Port));
    }
}