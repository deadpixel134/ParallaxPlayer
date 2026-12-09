import unittest

from benchmark import seek_sequence


def marker(code, position, tick):
    return {"id":code,"Position":position,"AudioPts":position,"Clock":tick,"Flags":1,
            "black":4,"flash":240 if code%256%60<3 else 4}


class SeekSequenceTests(unittest.TestCase):
    def test_stale_first_snapshot(self):
        marks=[marker(75,381.817,0),marker(76,73.2667,17),marker(77,73.2833,34)]
        self.assertEqual(seek_sequence(marks,False,1000),([4395,4396,4397],"later-playback-clock"))
        self.assertEqual(seek_sequence(marks[:2],False,1000),([],None))

    def test_absolute_pixels_across_epoch_boundary(self):
        ids=range(4558,4567)
        marks=[]
        for tick,fid in enumerate(ids):
            epoch,local=divmod(fid,240)
            marks.append(marker(local+256*((epoch>>(2*(local%4)))&3),381.817,tick*17))
        self.assertEqual(seek_sequence(marks,True,1000),(list(ids),"pixel-burst"))
        self.assertEqual(seek_sequence(marks[:3],True,1000),([],None))

    def test_conflicting_pixel_digits(self):
        marks=[marker(64,0,0),marker(65,0,17),marker(66,0,34),marker(67,0,51),marker(324,0,68)]
        self.assertEqual(seek_sequence(marks,True,1000),([],None))


if __name__=="__main__":
    unittest.main()
