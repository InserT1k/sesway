using Sesway.Core;
using Xunit;

namespace Sesway.Tests;

public class AnsibleTests
{
    private static Profile Ssh(string name, string host, string group = "", string user = "deploy", int port = 22) =>
        new(name, host, user, port, Group: group, Id: Guid.NewGuid());

    [Fact]
    public void InventoryHasFoldersTagsAndJumpsButNoSecrets()
    {
        var bastion = Ssh("Бастіон", "bastion.example.org", "Продакшн", "admin", 2222);
        var web = Ssh("web 1", "10.0.0.5", "Продакшн/web") with { Via = bastion.Id, Tags = "nginx", Environment = "prod",
            Auth = "key", KeyPath = OperatingSystem.IsWindows() ? @"C:\keys\id_ed25519" : "/home/me/.ssh/id_ed25519" };
        var db = Ssh("db", "fd00::7", "Продакшн/db") with { Via = web.Id };
        var rdp = new Profile("Windows", "win.example.org", "admin", 3389, Id: Guid.NewGuid(), Rdp: new Rdp());
        Profile[] all = [bastion, web, db, rdp];

        var text = Ansible.Inventory(all, all.Select(p => p.Id), true);
        Assert.Contains("    web-1:\n      ansible_host: \"10.0.0.5\"\n      ansible_user: \"deploy\"\n", text);
        Assert.Contains("ansible_port: 2222", text);
        Assert.Contains("ansible_ssh_private_key_file: ", text);
        Assert.Contains("ansible_ssh_common_args: \"-o ProxyJump=admin@bastion.example.org:2222\"", text);
        Assert.Contains("ProxyJump=admin@bastion.example.org:2222,deploy@10.0.0.5", text);
        Assert.Contains("    prodakshn:\n      hosts:\n        \"Бастіон\":\n      children:\n        prodakshn_db:", text);
        Assert.Contains("    nginx:\n", text);
        Assert.Contains("    prod:\n", text);
        Assert.DoesNotContain("win.example.org", text);
        Assert.DoesNotContain("ansible_password", text);
        Assert.DoesNotContain("ansible_ssh_pass", text);
        Assert.DoesNotContain("private_key_file", Ansible.Inventory(all, all.Select(p => p.Id), false));
        Assert.Throws<InvalidDataException>(() => Ansible.Inventory(all, [rdp.Id], true));
    }

    [Fact]
    public void ExportedInventoryImportsBackAsTheSameProfiles()
    {
        var bastion = Ssh("bastion", "bastion.example.org", "prod", "admin", 2222);
        var web = Ssh("web", "10.0.0.5", "prod/web") with { Via = bastion.Id, Tags = "nginx" };
        Profile[] all = [bastion, web];
        var preview = Ansible.Parse(Ansible.Inventory(all, all.Select(p => p.Id), true), "me");
        Assert.Empty(preview.Warnings);
        var back = preview.Profiles.Single(p => p.Name == "web");
        Assert.Equal(("10.0.0.5", "deploy", 22, "prod/web", "nginx"), (back.Host, back.User, back.Port, back.Group, back.Tags));
        var gate = preview.Profiles.Single(p => p.Name == "bastion");
        Assert.Equal(("admin", 2222, "prod"), (gate.User, gate.Port, gate.Group));
        Assert.Equal("bastion", preview.Jumps![Array.IndexOf(preview.Profiles, back)]);
    }

    [Fact]
    public void IniInventoryUsesGroupVariablesAndChildren()
    {
        const string ini = """
            # comment
            loose.example.org

            [web]
            web1 ansible_host=10.0.0.1 ansible_port=2201
            web2 ansible_host=10.0.0.2 ansible_user='ops user'
            web[03:09].example.org

            [db]
            db1 ansible_host=10.0.1.1 ansible_ssh_common_args='-J web1' ansible_password=secret

            [prod:children]
            web
            db

            [prod:vars]
            ansible_user=deploy

            [win]
            dc1 ansible_connection=winrm
            """;
        var preview = Ansible.Parse(ini, "me");
        var byName = preview.Profiles.ToDictionary(p => p.Name);
        Assert.Equal(("10.0.0.1", 2201, "deploy", "prod/web"), (byName["web1"].Host, byName["web1"].Port, byName["web1"].User, byName["web1"].Group));
        Assert.Equal("ops user", byName["web2"].User);
        Assert.Equal(("loose.example.org", "me", ""), (byName["loose.example.org"].Host, byName["loose.example.org"].User, byName["loose.example.org"].Group));
        Assert.Equal("prod/db", byName["db1"].Group);
        Assert.Equal("web1", preview.Jumps![Array.IndexOf(preview.Profiles, byName["db1"])]);
        Assert.DoesNotContain("dc1", byName.Keys);
        Assert.Contains(preview.Warnings, w => w.StartsWith("web[03:09]"));
        Assert.Contains(preview.Warnings, w => w.StartsWith("db1 · ansible_password"));
        Assert.Contains(preview.Warnings, w => w.Contains("winrm"));
        Assert.DoesNotContain(preview.Profiles, p => p.ToString().Contains("secret"));
    }

    [Fact]
    public void YamlInventoryWithCommentsListsAndFlowMaps()
    {
        const string yaml = """
            ---
            all:
              vars:
                ansible_user: root   # everyone
                packages:
                  - nginx
                  - curl
                motd: |
                  hello: there
              hosts:
                jump: {ansible_host: 192.0.2.10, ansible_port: 2022}
              children:
                app:
                  hosts:
                    "app-1":
                      ansible_host: "192.0.2.21"
                      ansible_ssh_private_key_file: ~/.ssh/app
                      ansible_ssh_common_args: "-o ProxyJump=root@192.0.2.10:2022"
                    app-2:
                  vars:
                    ansible_host: 192.0.2.22
            """;
        var preview = Ansible.Parse(yaml, "me");
        var byName = preview.Profiles.ToDictionary(p => p.Name);
        Assert.Equal(3, byName.Count);
        Assert.Equal(("192.0.2.10", 2022, "root"), (byName["jump"].Host, byName["jump"].Port, byName["jump"].User));
        Assert.Equal(("key", "", "app"), (byName["app-1"].Auth, byName["app-1"].KeyPath, byName["app-1"].Group));
        Assert.Equal("192.0.2.22", byName["app-2"].Host);
        Assert.Equal("jump", preview.Jumps![Array.IndexOf(preview.Profiles, byName["app-1"])]);
    }

    [Fact]
    public void GroupNamesAreAnsibleIdentifiers()
    {
        Assert.Equal("kyiv_dc", Ansible.GroupName("Київ DC"));
        Assert.Equal("g_2024", Ansible.GroupName("2024"));
        Assert.Equal("group", Ansible.GroupName("!!!"));
        Assert.Equal("web-1.prod", Ansible.HostName(" web 1.prod "));
    }
}
