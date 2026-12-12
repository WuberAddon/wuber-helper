# Test Fixtures

The `wtf-root` sample SavedVariables files are copied from the Wuber addon repository's seed test fixtures (`tests/fixtures/seeds/wtf-root/`).

Whole game folders (several accounts, junctions, a copied account folder, odd and old saved files, very large files, read-only files, a game outside Program Files) are not stored here: `RealFolders/WtfTree.cs` builds them in the temp folder for each test and removes them again. Every character and account name in them is made up.
