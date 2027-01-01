"""Source and evidence checks only."""
import unittest

import plan33 as p


class Plan(unittest.TestCase):
    def test_historical_projection(self):
        record = p.proposal()
        self.assertEqual(p.sha(p.encode(record)), "6072c1be2cc3a9319c2095bc7848f6e07fe9f92415e9d5faef45255d933ef396")
        self.assertEqual(len(record["schedule"]), 288)
        self.assertEqual(record["work"]["asset-held"]["counts"], "2048|0|2048")
        self.assertEqual(record["work"]["both-held"]["counts"], "0|0|4096")
        self.assertNotIn("observedFiles", record)

    def test_swapped_launch(self):
        order = p.plan.project()
        order[0], order[1] = order[1], order[0]
        with self.assertRaisesRegex(ValueError, "schedule"):
            p.project(order)

    def test_slot_identity(self):
        activities = [dict(id=i, name=name, inputs=args, effect=effect, type="int", guards=[], after=[])
                      for i, name, args, effect in [(1, "Parameter", [], "pure"), (2, "host.Asset", [1], "read"),
                                                   (3, "host.Offset", [1], "read"), (4, "Add", [2, 3], "pure")]]
        graph = dict(steps=[dict(activity=a) for a in activities], result=4, roots=[4])
        cil = {"strategy": "async-independent", "reason": "independent-int-pair",
               "async": dict(callbackSites=2, joinSites=1, sharedInputs=1)}
        info = dict(planSha256=p.GRAPH, document=dict(exports=[dict(name="Balance", plan=graph)]),
                    exports=[dict(name="Balance", cil=cil)])
        nodes = [dict(id=i, op="ClrCall", resource=k, inputs=[1]) for i, k in [(2, "Asset"), (3, "Offset")]]
        api = dict(exports=[dict(name="Balance", isAsync=True, clrImports=p.PROVIDERS, graph=dict(nodes=nodes))])
        p.check_graph(info, api)
        nodes[0]["resource"], nodes[1]["resource"] = "Offset", "Asset"
        with self.assertRaisesRegex(ValueError, "provider"):
            p.check_graph(info, api)
        activities[2]["inputs"] = [2]
        with self.assertRaisesRegex(ValueError, "plan"):
            p.check_graph(info, api)


if __name__ == "__main__":
    p.guard()
    unittest.main()
