namespace DualView.Server.Services;

public interface IViewTracker
{
    public void TrackMediaView(long mediaId);
    public void TrackCollectionView(long collectionId);
}
